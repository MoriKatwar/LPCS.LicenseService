using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Engine;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
{
    public class FeatureMapper : IFeatureMapper
    {
        private readonly LicenseDbContext _context;
        private readonly IOptimizationSettingsService _settings;
        private readonly ILogger<FeatureMapper> _logger;
        private readonly IPriceResolutionService _priceResolver;


        public FeatureMapper(
            LicenseDbContext context,
            IOptimizationSettingsService settings,
            ILogger<FeatureMapper> logger,
            IPriceResolutionService priceResolver)
        {
            _context = context;
            _settings = settings;
            _logger = logger;
            _priceResolver = priceResolver;
        }

        public async Task<int> MapTenantFeaturesAsync(Guid tenantId, Guid resellerId)
        {
            _logger.LogInformation("Step 2 — FeatureMapper starting for tenant {TenantId}", tenantId);

            var now = DateTimeOffset.UtcNow;

            // ── Resolve tenant settings (needed by RequiredComponentBuilder.Build) ─
            // FIX CS7036: Build(profile) → Build(profile, settings)
            var resolved = await _settings.ResolveAsync(tenantId, resellerId);

            // ── Load catalog + build PreparedCatalog (BitSet-based) ───────────────
            // FIX CS1503 arg2: ClampIfPresent expects BitSet not HashSet<string>
            // FIX CS1503 arg3: ClampIfPresent expects PreparedCatalog not string
            var (allSkus, prepared) = await CatalogEngine.PrepareFromDbAsync(_context);

            var allCatalogIds = new HashSet<string>(
                allSkus.Select(c => c.SkuId),
                StringComparer.OrdinalIgnoreCase);

            // ── Load profiles + assignments ───────────────────────────────────────
            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToListAsync();

            var assignments = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId && a.AssignmentStatus == "Active")
                .ToListAsync();

            var assignmentsByUser = assignments
                .GroupBy(a => a.TenantUserId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var existing = await _context.UserFeatureRequirements
                .Where(r => r.TenantId == tenantId)
                .ToDictionaryAsync(r => r.TenantUserId);

            var inserts = new List<UserFeatureRequirement>();

            foreach (var profile in profiles)
            {
                // ── Boolean feature flags ─────────────────────────────────────────
                var needsEmail = profile.UsesExchange || profile.RequiredExchangePlan != null;
                var needsEmailKiosk = profile.RequiredExchangePlan is "Kiosk" or "Kiosk+Archiving";
                var needsEmailPlan1 = profile.RequiredExchangePlan is "Plan1" or "Plan 1" or "Plan 1+Archiving";
                var needsEmailPlan2 = profile.RequiredExchangePlan is "Plan2" or "Plan 2" or "Plan 2 Inactive";
                var needsTeams = profile.UsesTeams;
                var needsSharePoint = profile.UsesSharePoint;
                var needsOneDrive = profile.UsesOneDrive;
                var needsWord = profile.UsesWord;
                var needsExcel = profile.UsesExcel;
                var needsPowerPoint = profile.UsesPowerPoint;
                var needsOfficeApps = profile.UsesLocalOffice || needsWord || needsExcel || needsPowerPoint;
                var needsAdvancedCompliance = needsEmailPlan2;
                var needsAdvancedSecurity = false;
                var needsAdvancedAnalytics = false;

                // Device management columns — sourced from UserActivityProfile
                // (populated by SyncDeviceUsageAsync / InventoryMerger).
                var needsIntune = profile.UsesIntune;
                var needsDefenderEndpoint = profile.UsesDefender;
                var needsWindowsEnterprise = profile.UsesWindowsEnterprise;

                // ── Build current coverage (BitSet) ───────────────────────────────
                var userAssignments = assignmentsByUser.GetValueOrDefault(
                    profile.TenantUserId, new List<UserLicenseAssignment>());

                // FIX CS1503 arg2: BuildCurrentCoverage returns BitSet (not HashSet<string>)
                var currentCoverage = BuildCurrentCoverage(userAssignments, prepared);

                // ── Build required components ─────────────────────────────────────
                // FIX CS7036: Build requires (profile, settings) — both args mandatory
                var requiredRaw = RequiredComponentBuilder.Build(profile, resolved);

                // ── Tier clamp ladders ────────────────────────────────────────────
                // FIX CS1503 arg2+3: ClampIfPresent(HashSet, BitSet, PreparedCatalog, params string[])
                // Old call: ClampIfPresent(required, currentCoverage, "A", "B", "C")
                //               arg3 was a string — matched wrong overload
                // New call: ClampIfPresent(required, currentCoverage, prepared, "A", "B", "C")
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage, prepared,
                    "ExOnline_Kiosk", "ExOnline_Plan1", "ExOnline_Plan2");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage, prepared,
                    "NonPurch_OneDriveKiosk", "Onedrive_Plan1", "Onedrive_Plan2");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage, prepared,
                    "NonPurch_SharepointKiosk", "Sharepoint_Plan1", "Sharepoint_Plan2");

                // Archive: only keep if current coverage already includes it
                if (requiredRaw.Contains("ExOnline_Arch") &&
                    prepared.ComponentIndex.TryGetValue("ExOnline_Arch", out var archIdx) &&
                    !currentCoverage.Test(archIdx))
                    requiredRaw.Remove("ExOnline_Arch");

                // ── Filter to known + currently covered components ─────────────────
                // FIX CS7036: FilterByCurrentCoverage requires (allIds, BitSet, PreparedCatalog, required, out dropped)
                // Old call was missing allCatalogIds as first arg and PreparedCatalog as third arg
                var requiredFinal = RequiredCoverageFilter.FilterByCurrentCoverage(
                    allCatalogIds, currentCoverage, prepared, requiredRaw, out _);

                // ── Derive MinimumTier from solver ────────────────────────────────
                string minimumTier;
                if (requiredFinal.Count == 0 ||
                    profile.ActivityStatus is "Inactive" or "Blocked" or "LongIdle")
                {
                    minimumTier = "None";
                }
                else
                {
                    // ── Resolve pricing (Tenant → Reseller → SuperAdmin → PriceList → ERP) ──
                    // Needed because OptimizationRequest.PriceMap is a required member — the
                    // solver prices candidates from THIS, never from raw catalog ERP price.
                    //
                    // NOTE: countryCode/currencyCode are hardcoded to match
                    // OptimizationOrchestrator.RunAsync's own defaults ("EU"/"EUR").
                    // If MapTenantFeaturesAsync's caller has tenant-specific
                    // country/currency available, pass them through as method
                    // parameters instead — same pattern as RunAsync(tenantId,
                    // resellerId, countryCode, currencyCode).
                    var priceMap = await _priceResolver.BuildPriceMapAsync(
                        allSkus, tenantId, resellerId,
                        countryCode: "NL",
                        currencyCode: "EUR",
                        segment: profile.Segment ?? "Commercial");

                    var req = new OptimizationRequest
                    {
                        Segment = resolved.TenantType ?? "Commercial",
                        UserType = string.IsNullOrWhiteSpace(profile.DetailedUserType)
                                               ? null : profile.DetailedUserType,
                        RequiredComponents = requiredFinal.ToArray(),
                        PriceMap = priceMap,    // ← the fix
                    };

                    var result = LicenseOptimizer.FindCheapest(
                        allSkus.Where(s => s.Purchasable && priceMap.ContainsKey(s.SkuId)).ToList(),
                        prepared,
                        req);

                    minimumTier = result.SelectedSkus.FirstOrDefault()?.Tier ?? "None";
                }

                // ── Upsert UserFeatureRequirement ─────────────────────────────────
                if (existing.TryGetValue(profile.TenantUserId, out var req2))
                {
                    req2.NeedsEmail = needsEmail;
                    req2.NeedsEmailKiosk = needsEmailKiosk;
                    req2.NeedsEmailPlan1 = needsEmailPlan1;
                    req2.NeedsEmailPlan2 = needsEmailPlan2;
                    req2.NeedsTeams = needsTeams;
                    req2.NeedsSharePoint = needsSharePoint;
                    req2.NeedsOneDrive = needsOneDrive;
                    req2.NeedsOfficeApps = needsOfficeApps;
                    req2.NeedsWord = needsWord;
                    req2.NeedsExcel = needsExcel;
                    req2.NeedsPowerPoint = needsPowerPoint;
                    req2.NeedsAdvancedCompliance = needsAdvancedCompliance;
                    req2.NeedsAdvancedSecurity = needsAdvancedSecurity;
                    req2.NeedsAdvancedAnalytics = needsAdvancedAnalytics;
                    req2.NeedsIntune = needsIntune;
                    req2.NeedsDefenderEndpoint = needsDefenderEndpoint;
                    req2.NeedsWindowsEnterprise = needsWindowsEnterprise;
                    req2.MinimumTier = minimumTier;
                    req2.ComputedAt = now;
                    req2.UpdatedAt = now;
                }
                else
                {
                    inserts.Add(new UserFeatureRequirement
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        TenantUserId = profile.TenantUserId,
                        NeedsEmail = needsEmail,
                        NeedsEmailKiosk = needsEmailKiosk,
                        NeedsEmailPlan1 = needsEmailPlan1,
                        NeedsEmailPlan2 = needsEmailPlan2,
                        NeedsTeams = needsTeams,
                        NeedsSharePoint = needsSharePoint,
                        NeedsOneDrive = needsOneDrive,
                        NeedsOfficeApps = needsOfficeApps,
                        NeedsWord = needsWord,
                        NeedsExcel = needsExcel,
                        NeedsPowerPoint = needsPowerPoint,
                        NeedsAdvancedCompliance = needsAdvancedCompliance,
                        NeedsAdvancedSecurity = needsAdvancedSecurity,
                        NeedsAdvancedAnalytics = needsAdvancedAnalytics,
                        NeedsIntune = needsIntune,
                        NeedsDefenderEndpoint = needsDefenderEndpoint,
                        NeedsWindowsEnterprise = needsWindowsEnterprise,
                        MinimumTier = minimumTier,
                        ComputedAt = now,
                        CreatedAt = now,
                        UpdatedAt = now,
                    });
                }
            }

            if (inserts.Count > 0)
                _context.UserFeatureRequirements.AddRange(inserts);

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Step 2 complete — {Count} feature profiles for tenant {TenantId}",
                profiles.Count, tenantId);

            return profiles.Count;
        }

        // ── Build BitSet coverage from current license assignments ────────────────
        // FIX: old BuildCurrentCoverageComponents returned HashSet<string>.
        //      TierClampRules and RequiredCoverageFilter both expect BitSet.
        //      Use PreparedCatalog.CoverageBits to build a BitSet directly.

        private static BitSet BuildCurrentCoverage(
            List<UserLicenseAssignment> assignments,
            PreparedCatalog prepared)
        {
            var covered = BitSet.Create(prepared.ComponentIndex.Count);

            foreach (var a in assignments)
            {
                // Resolve assignment → catalog SkuId
                string? skuId = null;

                if (!string.IsNullOrWhiteSpace(a.SkuPartNumber) &&
                    prepared.SkuById.ContainsKey(a.SkuPartNumber))
                    skuId = a.SkuPartNumber;

                else if (!string.IsNullOrWhiteSpace(a.SkuPartNumber) &&
                         prepared.AliasToId.TryGetValue(a.SkuPartNumber, out var aliasId))
                    skuId = aliasId;

                else if (!string.IsNullOrWhiteSpace(a.ProductName) &&
                         prepared.AliasToId.TryGetValue(a.ProductName, out var nameId))
                    skuId = nameId;

                if (skuId is null) continue;

                if (prepared.CoverageBits.TryGetValue(skuId, out var bits))
                    covered.OrWith(bits);
            }

            return covered;
        }
    }
}
