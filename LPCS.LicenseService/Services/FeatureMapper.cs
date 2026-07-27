using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
{
    public class FeatureMapper : IFeatureMapper
    {
        private readonly LicenseDbContext _context;
        private readonly ILogger<FeatureMapper> _logger;

        public FeatureMapper(LicenseDbContext context, ILogger<FeatureMapper> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<int> MapTenantFeaturesAsync(Guid tenantId)
        {
            _logger.LogInformation("Step 2 — FeatureMapper starting for tenant {TenantId}", tenantId);

            var now = DateTimeOffset.UtcNow;

            // Load catalog once — used for MinimumTier resolution via solver
            var catalog = await _context.LicenseComponentMaps
                .Where(c => c.IsActive)
                .ToListAsync();

            var resolver = new CatalogResolver(catalog);

            // Flat priceMap: SkuId → erp_commercial (Step 2 uses ERP only — no live prices needed)
            var priceMap = catalog
                .Where(c => c.Purchasable && c.ErpCommercial > 0)
                .ToDictionary(c => c.SkuId, c => c.ErpCommercial);

            // All catalog component IDs (for unknown-component filter)
            var allCatalogIds = new HashSet<string>(
                catalog.Select(c => c.SkuId),
                StringComparer.OrdinalIgnoreCase);

            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToListAsync();

            // Load current assignments for coverage calculation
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
                // ── Boolean flags (kept for report/diagnostic use) ────────────────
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

                // ── MinimumTier via solver (replaces sku_feature_map scan) ────────
                var userAssignments = assignmentsByUser.GetValueOrDefault(profile.TenantUserId, new());

                var currentCoverage = BuildCurrentCoverageComponents(userAssignments, catalog, resolver);

                var requiredRaw = RequiredComponentBuilder.Build(profile);

                // Clamp tiers to what user currently has
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                    "EXCHANGEDESKLESS", "EXCHANGESTANDARD", "EXCHANGEENTERPRISE");
                //TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                //    "NonPurch_OneDriveKiosk", "WACONEDRIVESTANDARD", "WACONEDRIVEENTERPRISE");
                //TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                //    "NonPurch_SharepointKiosk", "SHAREPOINTSTANDARD", "SHAREPOINTENTERPRISE");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                     "WACONEDRIVESTANDARD", "WACONEDRIVEENTERPRISE");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                    "SHAREPOINTSTANDARD", "SHAREPOINTENTERPRISE");


                if (requiredRaw.Contains("EXCHANGEARCHIVE_ADDON") &&
                    !currentCoverage.Contains("EXCHANGEARCHIVE_ADDON"))
                    requiredRaw.Remove("EXCHANGEARCHIVE_ADDON");

                // Filter to known + currently covered components
                var requiredFinal = RequiredCoverageFilter.FilterByCurrentCoverage(
                    allCatalogIds, currentCoverage, requiredRaw, out _);

                // Derive MinimumTier from solver — same logic as Steps 3-5
                string minimumTier;
                if (requiredFinal.Count == 0 ||
                    profile.ActivityStatus is "Inactive" or "Blocked" or "LongIdle")
                {
                    minimumTier = "None";
                }
                else
                {
                    var result = resolver.FindCheapest(
                        requiredFinal, priceMap,
                        allowFrontline: true,
                        minimumTierFloor: null,
                        segment: profile.Segment ?? "Commercial",
                        allowBusiness: true);

                    minimumTier = result.SelectedSkus.FirstOrDefault()?.Tier ?? "None";
                }

                // ── Write user_feature_requirements ──────────────────────────────
                if (existing.TryGetValue(profile.TenantUserId, out var req))
                {
                    req.NeedsEmail = needsEmail;
                    req.NeedsEmailKiosk = needsEmailKiosk;
                    req.NeedsEmailPlan1 = needsEmailPlan1;
                    req.NeedsEmailPlan2 = needsEmailPlan2;
                    req.NeedsTeams = needsTeams;
                    req.NeedsSharePoint = needsSharePoint;
                    req.NeedsOneDrive = needsOneDrive;
                    req.NeedsOfficeApps = needsOfficeApps;
                    req.NeedsWord = needsWord;
                    req.NeedsExcel = needsExcel;
                    req.NeedsPowerPoint = needsPowerPoint;
                    req.NeedsAdvancedCompliance = needsAdvancedCompliance;
                    req.NeedsAdvancedSecurity = needsAdvancedSecurity;
                    req.NeedsAdvancedAnalytics = needsAdvancedAnalytics;
                    req.MinimumTier = minimumTier;
                    req.ComputedAt = now;
                    req.UpdatedAt = now;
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
                        MinimumTier = minimumTier,
                        ComputedAt = now,
                        CreatedAt = now,
                        UpdatedAt = now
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

        private static HashSet<string> BuildCurrentCoverageComponents(
            List<UserLicenseAssignment> assignments,
            List<LicenseComponentMap> catalog,
            CatalogResolver resolver)
        {
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in assignments)
            {
                var entry = catalog.FirstOrDefault(c =>
                    string.Equals(c.SkuId, a.SkuPartNumber, StringComparison.OrdinalIgnoreCase) ||
                    (a.ProductName != null &&
                     string.Equals(c.ProductName, a.ProductName, StringComparison.OrdinalIgnoreCase)));
                if (entry == null) continue;
                covered.Add(entry.SkuId);
                foreach (var inc in resolver.GetAllIncludes(entry.SkuId))
                    covered.Add(inc);
            }
            return covered;
        }
    }
}
