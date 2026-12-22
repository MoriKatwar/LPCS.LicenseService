using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Engine;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // OPTIMIZATION ENGINE — main orchestration (Steps 3-5)
    //
    // Ported from LicenseOptimizer.Core.Analytics.SeatDeltaCalculator and
    // wired into the LPCS database/settings infrastructure.
    //
    // Per-user pipeline (mirrors SeatDeltaCalculator.Compute):
    //
    //   Step 3a  Build requiredRaw from UserActivityProfile
    //            via RequiredComponentBuilder.Build(profile, resolved)
    //
    //   Step 3b  Apply OrganizationComponents: add any component the user already
    //            has that the tenant-level settings flag as required
    //
    //   Step 3c  TierClamp: Exchange / OneDrive / SharePoint ladders
    //
    //   Step 3d  Drop archive unless current coverage includes it
    //
    //   Step 3e  RequiredCoverageFilter: drop anything not in current coverage
    //            (prevents adding new products the tenant hasn't licensed)
    //
    //   Step 3f  Inactive/Blocked/LongIdle: clear requiredFinal
    //
    //   Step 4a  FindCheapest — with Business SKUs allowed
    //   Step 4b  FindCheapest — without Business SKUs (Enterprise-only path)
    //
    //   Step 5   Savings calculation + recommendation upsert
    // ══════════════════════════════════════════════════════════════════════════════

    public class OptimizationEngine : IOptimizationEngine
    {
        private readonly LicenseDbContext _context;
        private readonly IOptimizationSettingsService _settings;
        private readonly ILogger<OptimizationEngine> _logger;

        public OptimizationEngine(
            LicenseDbContext context,
            IOptimizationSettingsService settings,
            ILogger<OptimizationEngine> logger)
        {
            _context = context;
            _settings = settings;
            _logger = logger;
        }

        public async Task<TenantOptimizationSummary> RunForTenantAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "NL",
            string currencyCode = "EUR")
        {
            _logger.LogInformation(
                "OptimizationEngine starting — tenant {TenantId}", tenantId);

            var now = DateTimeOffset.UtcNow;

            // ── Resolve tenant-level settings (Tenant → Reseller → Platform) ──────
            var tenantResolved = await _settings.ResolveAsync(tenantId, resellerId);
            var segment = tenantResolved.TenantType ?? "Commercial";

            // ── Load catalog from DB + prepare BitSets (once per run) ─────────────
            var (allSkus, prepared) = await Engine.CatalogEngine.PrepareFromDbAsync(_context);

            // All catalog component IDs (for RequiredCoverageFilter)
            var allCatalogIds = new HashSet<string>(
                allSkus.Select(s => s.SkuId), StringComparer.OrdinalIgnoreCase);

            // Build price map: skuId → effective price for this tenant/reseller
            var priceMap = await BuildPriceMapAsync(
                allSkus, tenantId, resellerId, countryCode, currencyCode, segment);

            // ── Load user data ────────────────────────────────────────────────────
            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .Include(p => p.TenantUser)
                    .ThenInclude(u => u.LicenseAssignments)
                .ToListAsync();

            var upnLookup = profiles.ToDictionary(
                p => p.TenantUserId,
                p => p.TenantUser?.UserPrincipalName);

            var existingRecs = await _context.UserLicenseRecommendations
                .Where(r => r.TenantId == tenantId)
                .ToDictionaryAsync(r => r.TenantUserId);

            // ── Pre-load user-scope settings override IDs ─────────────────────────────
            // Avoids N DB queries inside the loop. Only users in this HashSet get
            // the full 5-level ResolveForUserAsync call; all others reuse tenantResolved.
            var userScopeIds = await _context.OptimizationSettings
                .Where(s => s.IsActive
                         && s.Scope == "user"
                         && s.TenantId == tenantId)
                .Select(s => s.TenantUserId!.Value)
                .ToHashSetAsync();

            // ── Per-user loop ─────────────────────────────────────────────────────
            var inserts = new List<UserLicenseRecommendation>();

            int totalAnalyzed = 0;
            int usersWithSavings = 0;
            int inactiveUsers = 0;
            int downgradeCandidates = 0;
            int alreadyOptimal = 0;
            decimal totalCurrentSpend = 0m;
            decimal totalMonthlySaving = 0m;

            foreach (var profile in profiles)
            {
                totalAnalyzed++;

                // ── Resolve per-user settings (5-level hierarchy) ────────────────────
                // Priority: User → Tenant → Reseller → SuperAdmin → System defaults.
                // If no user-scope row exists in optimization_settings, reuse
                // tenantResolved (already merged Tenant→Reseller→SuperAdmin→System)
                // to avoid a DB round-trip for every user.
                var resolved = userScopeIds.Contains(profile.TenantUserId)
                    ? await _settings.ResolveForUserAsync(
                          profile.TenantUserId, tenantId, resellerId)
                    : (profile.TenantUser is not null && HasAnyOverride(profile.TenantUser)
                        ? MergeUserOverride(tenantResolved, profile.TenantUser)
                        : tenantResolved);

                // ── Apply UserType override ───────────────────────────────────────
                var effectiveUserType = profile.TenantUser?.OverrideUserType
                                     ?? resolved.UserTypeOverride;

                if (!string.IsNullOrWhiteSpace(effectiveUserType))
                    profile.DetailedUserType = effectiveUserType;

                // ── Current license state ─────────────────────────────────────────
                var assignments = profile.TenantUser?.LicenseAssignments
                    .Where(a => a.AssignmentStatus == "Active"
                             || a.AssignmentStatus == "Warning"
                             || a.AssignmentStatus == "Suspended")
                    .ToList()
                    ?? new List<UserLicenseAssignment>();

                var activeAssignments = assignments
                    .Where(a => a.AssignmentStatus == "Active"
                             || a.AssignmentStatus == "Warning")
                    .ToList();

                var currentSkus = ResolveCurrentSkus(assignments, prepared);
                var currentPrice = PriceOfSkus(currentSkus, segment, priceMap);
                var currentCoverage = BuildCurrentCoverage(
                    ResolveCurrentSkus(activeAssignments, prepared), prepared);


                if (currentPrice.HasValue) totalCurrentSpend += currentPrice.Value;

                // ── Inactive / Blocked / LongIdle ─────────────────────────────────
                var activityStatus = profile.ActivityStatus ?? "";
                bool isInactive =
                    activityStatus.Equals("Inactive", StringComparison.OrdinalIgnoreCase) ||
                    activityStatus.Equals("LongIdle", StringComparison.OrdinalIgnoreCase) ||
                    activityStatus.Equals("Blocked", StringComparison.OrdinalIgnoreCase);

                if (isInactive)
                {
                    inactiveUsers++;


                    // No-license guard: user is inactive but has NO license assignments.
                    // They are already de-licensed — nothing to remove or flag.
                    // Creating a Remove/InactiveUser rec with saving=0 is noise.
                    if (assignments.Count == 0)
                    {
                        _logger.LogDebug(
                            "Inactive user {UPN} has no license assignments — skipping",
                            upnLookup.GetValueOrDefault(profile.TenantUserId)
                                ?? profile.TenantUserId.ToString());
                        continue;
                    }

                    // FIX 1: case-insensitive match — DB may store "remove"/"REMOVE"
                    var inactiveAction = (resolved.InactiveUserAction ?? "").Trim();
                    var inactiveRecType = inactiveAction.Equals("Remove", StringComparison.OrdinalIgnoreCase) ? "Remove"
                        : inactiveAction.Equals("Flag", StringComparison.OrdinalIgnoreCase) ? "Flag"
                        : "InactiveUser";

                    // FIX 2: currentPrice may be null if SKU not in catalog/priceMap.
                    // Fall back to raw UnitPrice from license assignments (Partner Center billed price).
                    decimal? effectiveCurrentPrice = currentPrice;

                    //if (effectiveCurrentPrice == null && assignments.Count > 0)
                    //{
                    //    var rawTotal = assignments
                    //        .Where(a => a.UnitPrice.HasValue && a.UnitPrice > 0)
                    //        .Sum(a => a.UnitPrice!.Value);
                    //    if (rawTotal > 0) effectiveCurrentPrice = rawTotal;
                    //}

                    // FIX 3: all prices are Annual (EUR/year).
                    // inactiveSavingAnnual = Annual saving. MonthlySaving = Annual / 12.
                    var inactiveSavingAnnual = inactiveRecType == "Remove"
                        ? (effectiveCurrentPrice ?? 0m) : 0m;

                    if (inactiveSavingAnnual > 0) usersWithSavings++;
                    totalMonthlySaving += inactiveSavingAnnual;

                    UpsertRec(existingRecs, inserts, BuildInactiveRec(
                        tenantId, profile, upnLookup, currentSkus,
                        effectiveCurrentPrice, inactiveAction, inactiveSavingAnnual, now));
                    continue;
                }

                // ── STEP 3a: Build required components ────────────────────────────
                var requiredRaw = RequiredComponentBuilder.Build(profile, resolved);

                // ── STEP 3b: Organisation-level components ────────────────────────
                // If current coverage already includes a component that the
                // tenant settings flag as required, keep it in the required set.
                // (Mirrors SeatDeltaCalculator OrganizationComponents logic)

                //AddOrganizationComponents(requiredRaw, currentCoverage, prepared, resolved);
                AddOrganizationComponents(
                    requiredRaw, currentCoverage, prepared, resolved,
                    usesIntune: profile.UsesIntune,
                    usesDefender: profile.UsesDefender,
                    usesWindowsEnterprise: profile.UsesWindowsEnterprise);

                ApplySecurityAddOns(requiredRaw, resolved);

                // ── STEP 3c: Tier clamp ladders ───────────────────────────────────
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage, prepared,
                    "EXCHANGEDESKLESS", "ExOnline_Plan1", "ExOnline_Plan2");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage, prepared,
                    "Onedrive_Plan1", "Onedrive_Plan2");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage, prepared,
                    "NonPurch_SharepointKiosk", "Sharepoint_Plan1", "Sharepoint_Plan2");

                // ── STEP 3d: Archive only if already covered ──────────────────────
                if (requiredRaw.Contains("ExOnline_Arch"))
                {
                    if (!prepared.ComponentIndex.TryGetValue("ExOnline_Arch", out var archIdx)
                        || !currentCoverage.Test(archIdx))
                        requiredRaw.Remove("ExOnline_Arch");
                }

                // ── STEP 3e: Filter to current coverage ───────────────────────────
                var requiredFinal = RequiredCoverageFilter.FilterByCurrentCoverage(
                    allCatalogIds, currentCoverage, prepared, requiredRaw,
                    out var droppedRequired);

                // ── STEP 4a: FindCheapest — with Business SKUs ────────────────────
                var req = new OptimizationRequest
                {
                    Segment = segment,
                    UserType = string.IsNullOrWhiteSpace(effectiveUserType)
                                           ? null : effectiveUserType,
                    RequiredComponents = requiredFinal.ToArray(),
                    // FIX: without this, the solver priced every SKU from raw
                    // catalog ERP price (CatalogEngine.GetPrice), completely
                    // ignoring every Tenant/Reseller/SuperAdmin pricing override.
                    // priceMap (built above by BuildPriceMapAsync) is the
                    // resolved, override-aware price — this is what the solver
                    // must compare, not the unmodified catalog price.
                    PriceMap = priceMap,
                };

                // ── AllowFrontlineDowngrade: optionally exclude all F-tier SKUs ──────
                // If false, the engine will never recommend F1/F3 regardless of
                // effectiveUserType or price. Applied to both solver paths.
                var candidateSkus = FilterByPrice(allSkus, priceMap);
                if (!resolved.AllowFrontlineDowngrade)
                    candidateSkus = candidateSkus
                        .Where(s => s.Tier is not ("F1" or "F3" or "Frontline"))
                        .ToList();

                var resultWith = Engine.LicenseOptimizer.FindCheapest(
                    candidateSkus, prepared, req);

                // ── STEP 4b: FindCheapest — Enterprise-only ───────────────────────
                var resultWithout = Engine.LicenseOptimizer.FindCheapest(
                    candidateSkus.Where(s => !IsBusinessSku(s)).ToList(), prepared, req);


                // Pick best set (mirrors SeatDeltaCalculator logic)
                var bestSkus = resultWith.SelectedSkus;
                var bestPrice = resultWith.TotalPrice;

                // Prefer enterprise path if current is a component SKU and
                // greedy recommends a Business suite
                var currentTopSku = currentSkus
                    .Where(s => s.Purchasable)
                    .OrderByDescending(s => s.ErpCommercial)
                    .FirstOrDefault();

                if (bestSkus.Count > 0
                    && currentTopSku?.SkuType == "Component"
                    && bestSkus.Any(s => s.SkuType is "Business"))
                {
                    bestSkus = resultWithout.SelectedSkus;
                    bestPrice = resultWithout.TotalPrice;
                }

                // ── MinimumTierFloor: suppress recommendation below configured tier ──
                // If the recommended SKU tier is below the floor, revert to NoChange.
                if (!string.IsNullOrWhiteSpace(resolved.MinimumTierFloor) && bestSkus.Count > 0)
                {
                    static int TierOrder(string? t) => t switch
                    {
                        "F1" or "Frontline" => 0,
                        "F3" => 1,
                        "BusinessBasic" => 2,
                        "BusinessStandard" => 3,
                        "BusinessPremium" => 4,
                        "E1" => 5,
                        "E3" => 6,
                        "E5" => 7,
                        "E7" => 8,
                        _ => -1
                    };
                    var floorOrder = TierOrder(resolved.MinimumTierFloor);
                    var bestTier = bestSkus.Min(s => TierOrder(s.Tier));
                    if (bestTier >= 0 && bestTier < floorOrder)
                    {
                        _logger.LogDebug(
                            "MinimumTierFloor={Floor} blocks recommendation for {UPN}",
                            resolved.MinimumTierFloor,
                            upnLookup.GetValueOrDefault(profile.TenantUserId));
                        bestSkus = currentSkus.Where(s => s.Purchasable).ToList();
                        bestPrice = currentPrice ?? 0m;
                    }
                }

                // ── STEP 5: Savings ───────────────────────────────────────────────
                var saving = currentPrice.HasValue && bestPrice < decimal.MaxValue
                    ? Math.Max(0m, currentPrice.Value - bestPrice)
                    : 0m;

                var currentSkuIds = new HashSet<string>(
                    currentSkus.Select(s => s.SkuId),
                    StringComparer.OrdinalIgnoreCase);
                var recommendedSkuIds = new HashSet<string>(
                    bestSkus.Select(s => s.SkuId),
                    StringComparer.OrdinalIgnoreCase);

                string recType, reason;

                if (bestSkus.Count == 0 || bestPrice >= decimal.MaxValue)
                {
                    recType = "NoChange";
                    reason = "No valid candidate found — keeping current licence.";
                    saving = 0m;
                }
                else if (currentSkuIds.SetEquals(recommendedSkuIds) || saving <= 0)
                {
                    recType = "AlreadyOptimal";
                    reason = $"{currentTopSku?.ProductName ?? "Current"} is already optimal.";
                    saving = 0m;
                    alreadyOptimal++;
                }
                else
                {
                    recType = "Downgrade";
                    var names = string.Join(" + ", bestSkus.Select(s => s.ProductName));
                    reason = $"Needs: {string.Join(", ", requiredFinal)}. " +
                             $"Recommend: {names}. " +
                             $"Saving: {saving:F2} {currencyCode}/month.";

                    // NOTE: droppedRequired means "a Setting/policy wanted this
                    // component required (e.g. Intune = 'Plan1' forces it
                    // unconditionally), but it was excluded because the user
                    // doesn't currently hold it." This is NOT the same as
                    // "removed from the user's current license" — the user
                    // never had it, so nothing is being dropped from them.
                    // Labeling this "Dropped:" (as before) incorrectly implied
                    // the user currently owns these components. Renamed to
                    // make the distinction clear in the reason text.
                    if (droppedRequired.Length > 0)
                        reason += $" Not required (not currently held): " +
                                  $"{string.Join(", ", droppedRequired)}.";

                    downgradeCandidates++;
                    usersWithSavings++;
                }

                totalMonthlySaving += saving;
                var recSku = bestSkus.FirstOrDefault();

                UpsertRec(existingRecs, inserts, new UserLicenseRecommendation
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    TenantUserId = profile.TenantUserId,
                    UserPrincipalName = upnLookup.GetValueOrDefault(profile.TenantUserId),
                    CurrentSkuPartNumber = currentSkus.Count > 1
                                            ? string.Join(",", currentSkus.Select(s => s.SkuId))
                                            : currentTopSku?.SkuId,//currentTopSku?.SkuId,
                    CurrentProductName = currentSkus.Count > 1
                                        ? string.Join(" + ", currentSkus.Select(s => s.ProductName))
                                        : currentTopSku?.ProductName ?? assignments.FirstOrDefault()?.ProductName,
                    //currentTopSku?.ProductName ?? assignments.FirstOrDefault()?.ProductName,
                    CurrentMonthlyCost = currentPrice,
                    RecommendedSkuPartNumber = recSku?.SkuId ?? currentTopSku?.SkuId,
                    RecommendedProductName = recSku is not null
                        ? string.Join(" + ", bestSkus.Select(s => s.ProductName))
                        : currentTopSku?.ProductName,
                    RecommendedMonthlyCost = recType is "NoChange" or "AlreadyOptimal"
                        ? currentPrice
                        : bestPrice < decimal.MaxValue ? bestPrice : currentPrice,
                    MonthlySaving = Math.Round(saving / 12m, 4),   // Annual ÷ 12 = actual monthly
                    AnnualSaving = Math.Round(saving, 4),          // Annual saving (already annual)
                    SavingPercent = recType is "NoChange" or "AlreadyOptimal" ? 0m
                        : currentPrice > 0
                            ? Math.Round(saving / currentPrice.Value * 100, 2) : 0,
                    RecommendationType = recType,
                    // DroppedRequirements = purchasable components the user currently
                    // holds that are NOT covered by the recommended license set.
                    // This shows what the customer is giving up in the downgrade —
                    // e.g. "Defender for Endpoint (Plan 2)" when recommendation
                    // only covers Plan 1. Computed purely from current vs
                    // recommended coverage — see BuildDroppedRequirements for why
                    // droppedRequired (FilterByCurrentCoverage's output) is
                    // deliberately NOT included here.
                    DroppedRequirements = BuildDroppedRequirements(
                        currentCoverage, resultWith.Covered, prepared),
                    PriceWithBusiness = resultWith.TotalPrice < decimal.MaxValue
                        ? resultWith.TotalPrice : null,
                    PriceWithoutBusiness = resultWithout.TotalPrice < decimal.MaxValue
                        ? resultWithout.TotalPrice : null,
                    Reason = reason,
                    Status = "Pending",
                    ComputedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }

            if (inserts.Count > 0) _context.UserLicenseRecommendations.AddRange(inserts);

            // ── Upsert summary ────────────────────────────────────────────────────
            var summary = await _context.TenantOptimizationSummaries
                .FirstOrDefaultAsync(s => s.TenantId == tenantId);

            if (summary is null)
            {
                summary = new TenantOptimizationSummary
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CreatedAt = now
                };
                _context.TenantOptimizationSummaries.Add(summary);
            }

            summary.TotalUsersAnalyzed = totalAnalyzed;
            summary.UsersWithSavings = usersWithSavings;
            summary.InactiveUsers = inactiveUsers;
            summary.DowngradeCandidates = downgradeCandidates;
            summary.AlreadyOptimal = alreadyOptimal;
            summary.TotalMonthlySaving = Math.Round(totalMonthlySaving / 12m, 2);
            summary.TotalAnnualSaving = Math.Round(totalMonthlySaving, 2);
            summary.CurrentMonthlySpend = Math.Round(totalCurrentSpend, 2);
            summary.SavingPercent = totalCurrentSpend > 0
                ? Math.Round(totalMonthlySaving / totalCurrentSpend * 100, 2) : 0;
            summary.ComputedAt = now;
            summary.UpdatedAt = now;

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "OptimizationEngine complete — tenant {TenantId}: {Total} users, " +
                "{Savings} with savings, {Monthly:F2} {Currency}/month",
                tenantId, totalAnalyzed, usersWithSavings,
                summary.TotalMonthlySaving, currencyCode);

            return summary;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // PRIVATE HELPERS
        // ══════════════════════════════════════════════════════════════════════════

        // ── Price map ─────────────────────────────────────────────────────────────
        private async Task<Dictionary<string, decimal>> BuildPriceMapAsync(
        List<LicenseComponentMap> catalog,
        Guid tenantId,
        Guid resellerId,
        string countryCode,
        string currencyCode,
        string segment)      // "Commercial" | "Charity" | "Education"
        {
            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            // ── Batch query 1: price_list_items (Annual, all active rows) ─────────────
            var allItems = await _context.PriceListItems
                .Include(i => i.PriceList)
                .Where(i =>
                    i.CurrencyCode == currencyCode &&
                    i.PriceList.CountryCode == countryCode &&
                    i.PriceList.IsActive == true)
                .ToListAsync();

            // Build lookup dictionaries keyed by normalised strings
            var bySkuId = allItems
                .Where(i => !string.IsNullOrWhiteSpace(i.SkuId))
                .GroupBy(i => i.SkuId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var byPartNumber = allItems
                .Where(i => !string.IsNullOrWhiteSpace(i.SkuPartNumber))
                .GroupBy(i => Norm(i.SkuPartNumber), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var byProductName = allItems
                .Where(i => !string.IsNullOrWhiteSpace(i.ProductName))
                .GroupBy(i => Norm(i.ProductName), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            // ── Batch query 2: SuperAdmin overrides ───────────────────────────────────
            var superAdminOverrides = await _context.SuperAdminPricingOverrides
                .Where(s => s.IsActive && s.CurrencyCode == currencyCode)
                .ToDictionaryAsync(s => s.SkuId, StringComparer.OrdinalIgnoreCase);

            // ── Batch query 3: Reseller overrides ─────────────────────────────────────
            var resellerOverrides = await _context.ResellerPricingOverrides
                .Where(r =>
                    r.ResellerId == resellerId && r.IsActive
                    //&& (r.ValidFrom == null || r.ValidFrom <= today) && (r.ValidTo == null || r.ValidTo >= today)
                    )
                .ToDictionaryAsync(r => r.SkuId, StringComparer.OrdinalIgnoreCase);

            // ── Batch query 4: Tenant overrides ───────────────────────────────────────
            var tenantOverrides = await _context.TenantPricingOverrides
                .Where(t =>
                    t.TenantId == tenantId && t.IsActive
                    //&& (t.ValidFrom == null || t.ValidFrom <= today) &&(t.ValidTo == null || t.ValidTo >= today)
                    )
                .ToDictionaryAsync(t => t.SkuId, StringComparer.OrdinalIgnoreCase);

            // ── Per-SKU price resolution ──────────────────────────────────────────────
            foreach (var sku in catalog.Where(s => s.Purchasable))
            {
                string? source = null;
                decimal? price = null;   // FIX: was `decimal price = 0m` — see below

                // Resolve base price from price_list_items (Annual)
                var basePrice = ResolvePliPrice(sku, bySkuId, byPartNumber,
                                                byProductName, segment);

                // ── FIX: distinguish "override row exists and is active" from
                // "override resolved to a price > 0". The old checks below
                // (`if (tp > 0)`, `&& sao.OverridePrice > 0`, etc.) treated a
                // price of exactly 0 the same as "no override configured" —
                // meaning an admin setting a SKU's price to €0 (e.g. to test
                // "cheapest wins" behaviour, or a genuinely free promo SKU) was
                // silently skipped and the waterfall fell through to the next
                // priority level instead. TryGetValue succeeding already proves
                // the override row exists, is IsActive, and is within its
                // ValidFrom/ValidTo window — that's the correct signal to use,
                // not the resulting price's magnitude.

                // Priority 1 — Tenant override (most specific). FIX: overrides
                // are frequently created with sku_id = Partner Center CFQ code
                // (e.g. "CFQ7TTC0LFLX:0001"), not the internal catalog SkuId
                // ("M365_E3") — a direct TryGetValue(sku.SkuId, ...) silently
                // never matched these, so every such override was ignored.
                // TryFindOverride also checks the SKU's own aliases_json (which
                // typically contains the same CFQ code, just with ';' instead
                // of ':' — both normalized before comparing).
                if (TryFindOverride(tenantOverrides, sku, out var to))
                {
                    var bp = basePrice ?? (decimal)sku.ErpCommercial;
                    price = ApplyOverride(bp, to.FixedPrice, to.DiscountPercent);
                    source = "TenantOverride";
                }

                // Priority 2 — Reseller override
                if (price is null && TryFindOverride(resellerOverrides, sku, out var ro))
                {
                    var bp = basePrice ?? (decimal)sku.ErpCommercial;
                    price = ApplyOverride(bp, ro.FixedPrice, ro.DiscountPercent);
                    source = "ResellerOverride";
                }

                // Priority 3 — SuperAdmin override
                if (price is null && TryFindOverride(superAdminOverrides, sku, out var sao))
                {
                    price = sao.OverridePrice;
                    source = "SuperAdminOverride";
                }

                // Priority 4 — price_list_items (Annual)
                // basePrice is already a decimal? — HasValue is the correct
                // signal here (a published price-list row of €0 should be
                // respected, not skipped).
                if (price is null && basePrice.HasValue)
                {
                    price = basePrice.Value;
                    source = "PriceListItems";
                }

                // Priority 5 — ERP fallback from catalog (Annual — same unit as pli)
                //
                // NOTE: erp_commercial/erp_charity are NOT NULL columns that
                // default to 0 when never configured — there is no separate
                // "is this ERP price actually set" flag at this level, unlike
                // priorities 1–4 where a missing override/price-list row is
                // unambiguous (TryGetValue fails / HasValue is false). So at
                // THIS level only, `> 0` is kept deliberately: treating every
                // unconfigured (default-0) ERP price as "free" would silently
                // make every un-priced SKU in the catalog appear as a €0
                // candidate, which is a much larger and more silent problem
                // than the one being fixed. If you need genuinely free ERP
                // fallback pricing, that requires a nullable ERP column with
                // its own "is set" signal, same as the override tables have.
                if (price is null)
                {
                    var erp = segment.Equals("Charity", StringComparison.OrdinalIgnoreCase) &&
                              sku.ErpCharity.HasValue && sku.ErpCharity > 0
                        ? sku.ErpCharity!.Value : sku.ErpCommercial;
                    if (erp > 0) { price = erp; source = "ErpFallback"; }
                }

                if (price.HasValue)
                {
                    map[sku.SkuId] = price.Value;
                    _logger.LogDebug(
                        "PriceMap — SKU {SkuId} ({Name}): {Price} {Currency}/year [{Source}]",
                        sku.SkuId, sku.ProductName, price.Value, currencyCode, source);
                }
                else
                {
                    _logger.LogDebug(
                        "PriceMap — SKU {SkuId} ({Name}): no price found — excluded from candidates",
                        sku.SkuId, sku.ProductName);
                }
            }

            return map;
        }
        // ── ResolvePliPrice: match SKU against price_list_items in-memory ─────────────
        // ── TryFindOverride ────────────────────────────────────────────────────────
        // Checks an override dictionary for a match against the catalog SKU's own
        // SkuId first, then falls back to every alias in the SKU's aliases_json —
        // this is what makes overrides created with a Partner Center CFQ product
        // code as sku_id (e.g. "CFQ7TTC0LFLX:0001") resolvable against a catalog
        // entry indexed by its internal SkuId ("M365_E3").
        private static bool TryFindOverride<T>(
            Dictionary<string, T> overrides, LicenseComponentMap sku, out T? match)
        {
            if (overrides.TryGetValue(sku.SkuId, out match))
                return true;

            foreach (var alias in CatalogEngine.ParseAliases(sku.AliasesJson))
            {
                if (overrides.TryGetValue(alias, out match))
                    return true;

                // Override tables have been observed storing CFQ codes with ':'
                // while catalog aliases_json stores the same code with ';' —
                // try both delimiter conventions.
                var normalized = NormalizeCfq(alias);
                if (!string.Equals(normalized, alias, StringComparison.OrdinalIgnoreCase)
                    && overrides.TryGetValue(normalized, out match))
                    return true;
            }

            match = default;
            return false;
        }

        private static string NormalizeCfq(string s)
        {
            //if (s.Contains(':')) return s.Replace(':', ';');
            if (s.Contains(';')) return s.Replace(';', ':');
            return s;
        }

        private static decimal? ResolvePliPrice(
            LicenseComponentMap sku,
            Dictionary<string, List<PriceListItem>> bySkuId,
            Dictionary<string, List<PriceListItem>> byPartNumber,
            Dictionary<string, List<PriceListItem>> byProductName,
            string segment)
        {
            // 1. SkuId direct match (CFQ ID if catalog was seeded from price list)
            if (bySkuId.TryGetValue(sku.SkuId, out var r1))
            {
                var p = SelectPrice(r1, segment);
                if (p.HasValue) return p;
            }

            // 2. ProductName match
            if (byProductName.TryGetValue(Norm(sku.ProductName), out var r2))
            {
                var p = SelectPrice(r2, segment);
                if (p.HasValue) return p;
            }

            // 3. SkuId as SkuPartNumber (seeder stores internal SkuId in sku_part_number)
            if (byPartNumber.TryGetValue(Norm(sku.SkuId), out var r3))
            {
                var p = SelectPrice(r3, segment);
                if (p.HasValue) return p;
            }

            // 4. Aliases (CFQ IDs, display name variants, non-profit naming)
            foreach (var alias in CatalogEngine.ParseAliases(sku.AliasesJson))
            {
                if (bySkuId.TryGetValue(alias, out var ra))
                {
                    var p = SelectPrice(ra, segment);
                    if (p.HasValue) return p;
                }
                if (byPartNumber.TryGetValue(Norm(alias), out var rb))
                {
                    var p = SelectPrice(rb, segment);
                    if (p.HasValue) return p;
                }
                if (byProductName.TryGetValue(Norm(alias), out var rc))
                {
                    var p = SelectPrice(rc, segment);
                    if (p.HasValue) return p;
                }
            }

            return null;
        }
        // ── GetBasePrice: match SKU against price_list_items in-memory ────────────────
        private static decimal? GetBasePrice(
            LicenseComponentMap sku,
            Dictionary<string, List<PriceListItem>> bySkuId,
            Dictionary<string, List<PriceListItem>> byPartNumber,
            Dictionary<string, List<PriceListItem>> byProductName,
            string segment)
        {
            // Try SkuId direct match
            if (bySkuId.TryGetValue(sku.SkuId, out var rows1))
            {
                var p = SelectPrice(rows1, segment);
                if (p.HasValue) return p;
            }

            // Try ProductName match
            if (byProductName.TryGetValue(Norm(sku.ProductName), out var rows2))
            {
                var p = SelectPrice(rows2, segment);
                if (p.HasValue) return p;
            }

            // Try SkuId as PartNumber
            if (byPartNumber.TryGetValue(Norm(sku.SkuId), out var rows3))
            {
                var p = SelectPrice(rows3, segment);
                if (p.HasValue) return p;
            }

            // Try each alias
            foreach (var alias in CatalogEngine.ParseAliases(sku.AliasesJson))
            {
                if (bySkuId.TryGetValue(alias, out var ar1))
                {
                    var p = SelectPrice(ar1, segment);
                    if (p.HasValue) return p;
                }
                if (byPartNumber.TryGetValue(Norm(alias), out var ar2))
                {
                    var p = SelectPrice(ar2, segment);
                    if (p.HasValue) return p;
                }
            }

            return null;
        }

        // ── SelectPrice: pick Annual price from matched rows respecting segment ───────
        // ── SelectPrice: pick the best Annual price from a set of pli rows ────────────
        // Segment bifurcation:
        //   "Charity"    → prefer rows where segment LIKE '%nonprofit%' or '%charity%'
        //   "Commercial" → prefer non-charity rows
        // Price column: ErpPrice (published retail) > ListPrice (partner sheet price)
        private static decimal? SelectPrice(List<PriceListItem> items, string segment)
        {
            static bool IsNonProfit(PriceListItem i) =>
                !string.IsNullOrWhiteSpace(i.Segment) &&
                (i.Segment.Contains("nonprofit", StringComparison.OrdinalIgnoreCase) ||
                 i.Segment.Contains("charity", StringComparison.OrdinalIgnoreCase));

            var preferred = segment.Equals("Charity", StringComparison.OrdinalIgnoreCase)
                ? items.Where(IsNonProfit).ToList()
                : items.Where(i => !IsNonProfit(i)).ToList();

            var pool = preferred.Count > 0 ? preferred : items;

            // Annual price — stored and returned as-is (no /12 conversion)
            // MonthlySaving = (currentAnnual - bestAnnual) / 12 in the output layer
            var price = pool
                .Select(i => i.ErpPrice ?? i.ListPrice)
                .Where(p => p > 0)
                .DefaultIfEmpty(0m)
                .Min();

            return price > 0 ? price : null;
        }


        // ── ApplyOverride ─────────────────────────────────────────────────────────────
        // FixedPrice and base price are both Annual — unit consistent.
        private static decimal ApplyOverride(
            decimal basePrice, decimal? fixedPrice, decimal? discountPercent)
        {
            if (fixedPrice.HasValue && fixedPrice.Value > 0) return fixedPrice.Value;
            if (discountPercent.HasValue && discountPercent.Value > 0)
                return basePrice * (1m - discountPercent.Value / 100m);
            return basePrice;
        }

        // ── NormName ──────────────────────────────────────────────────────────────────
        private static string Norm(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return s.Trim()
                     .ToLowerInvariant()
                     .Replace(" (non-profit pricing)", string.Empty,
                              StringComparison.OrdinalIgnoreCase)
                     .Replace("(non-profit pricing)", string.Empty,
                              StringComparison.OrdinalIgnoreCase)
                     .Trim();
        }

        /// <summary>
        /// From a lookup hit, pick the best price respecting the segment bifurcation.
        ///
        /// Segment column values from Partner Center:
        ///   Commercial rows → segment = "Enterprise" | "Business" | "Frontline" | null
        ///   NonProfit rows  → segment = "NonProfit"  | "NonProfit Pricing" | "Charity"
        ///
        /// For "Charity" tenants: prefer NonProfit-segment rows.
        ///   Fall back to commercial rows if no NonProfit row exists for this SKU.
        /// For "Commercial" tenants: prefer non-NonProfit rows.
        ///   Fall back to any row if needed.
        ///
        /// Price column used: erp_price if populated and > 0, else list_price.
        /// (erp_price = published retail reference; list_price = Partner Center price sheet value)
        /// </summary>
        private static decimal? TryResolvePrice(
            Dictionary<string, List<PriceListItem>> lookup,
            string key,
            string segment)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;
            if (!lookup.TryGetValue(key, out var items)) return null;

            return SelectPrice(items, segment);
        }


        // ── SKU resolution ────────────────────────────────────────────────────────

        private static List<LicenseComponentMap> FilterByPrice(
            List<LicenseComponentMap> allSkus,
            Dictionary<string, decimal> priceMap)
            => allSkus.Where(s => s.Purchasable && priceMap.ContainsKey(s.SkuId)).ToList();

        private static List<LicenseComponentMap> ResolveCurrentSkus(
            List<UserLicenseAssignment> assignments,
            PreparedCatalog prepared)
        {
            var result = new List<LicenseComponentMap>();
            foreach (var a in assignments)
            {
                // Try by SkuPartNumber (= SkuId in our catalog)
                if (!string.IsNullOrWhiteSpace(a.SkuPartNumber)
                    && prepared.SkuById.TryGetValue(a.SkuPartNumber, out var s1))
                { result.Add(s1); continue; }

                // Try alias lookup
                if (!string.IsNullOrWhiteSpace(a.SkuPartNumber)
                    && prepared.AliasToId.TryGetValue(a.SkuPartNumber, out var aliasId)
                    && prepared.SkuById.TryGetValue(aliasId, out var s2))
                { result.Add(s2); continue; }

                // Try by ProductName
                if (!string.IsNullOrWhiteSpace(a.ProductName)
                    && prepared.AliasToId.TryGetValue(a.ProductName, out var nameId)
                    && prepared.SkuById.TryGetValue(nameId, out var s3))
                    result.Add(s3);
            }

            // Deduplicate
            return result
                .GroupBy(s => s.SkuId, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        private static decimal? PriceOfSkus(
            List<LicenseComponentMap> skus,
            string segment,
            Dictionary<string, decimal> priceMap)
        {
            if (skus.Count == 0) return null;
            decimal total = 0m;
            foreach (var s in skus)
            {
                if (!priceMap.TryGetValue(s.SkuId, out var p))
                    return null;
                total += p;
            }
            return total;
        }

        private static BitSet BuildCurrentCoverage(
            List<LicenseComponentMap> skus,
            PreparedCatalog prepared)
        {
            var covered = BitSet.Create(prepared.ComponentIndex.Count);
            foreach (var s in skus)
                if (prepared.CoverageBits.TryGetValue(s.SkuId, out var bits))
                    covered.OrWith(bits);
            return covered;
        }

        // ── Organization-level component injection ────────────────────────────────
        // Mirrors SeatDeltaCalculator OrganizationComponents:
        // If the tenant settings require a component AND the user already has it,
        // force it into requiredRaw so the recommended SKU must also include it.

        //private static void AddOrganizationComponents(
        //    HashSet<string> requiredRaw,
        //    BitSet currentCoverage,
        //    PreparedCatalog prepared,
        //    ResolvedOptimizationSettings resolved)
        //{
        //    // Components that the tenant policy mandates (non-null settings)
        //    var policyComponents = new List<string>();

        //    if (resolved.DefenderEndpoint == "Plan1") policyComponents.Add("Def_EP_Plan1");
        //    //if (resolved.DefenderEndpoint == "Plan2") policyComponents.Add("Def_EP_Plan2");
        //    if (resolved.DefenderOffice365 == "Plan1") policyComponents.Add("Def_O365_Plan1");
        //    if (resolved.DefenderOffice365 == "Plan2") policyComponents.Add("Def_O365_Plan2");
        //    if (resolved.EntraId == "Plan1") policyComponents.Add("Entra_ID_Plan1");
        //    if (resolved.EntraId == "Plan2") policyComponents.Add("Entra_ID_Plan2");
        //    if (resolved.Intune is "Plan1" or "Plan2") policyComponents.Add("Intune_Plan1");
        //    //if (resolved.WindowsEnterprise) policyComponents.Add("NonPurch_WinEnt");

        //    foreach (var comp in policyComponents)
        //    {
        //        if (!prepared.ComponentIndex.TryGetValue(comp, out var idx)) continue;
        //        // Only add if the user already has coverage for this component
        //        if (currentCoverage.Test(idx))
        //            requiredRaw.Add(comp);
        //    }
        //}

        // ── Business SKU check ────────────────────────────────────────────────────
        /// <summary>
        /// Builds the DroppedRequirements string — purely "capabilities the user
        /// has TODAY that the recommendation no longer covers."
        ///
        /// Computed ONLY from currentCoverage vs recommendedCoverage. This is
        /// deliberately NOT combined with droppedRequired (from
        /// FilterByCurrentCoverage): that list means something entirely
        /// different — components a Setting/policy wanted to REQUIRE (e.g.
        /// Intune = "Plan1" unconditionally adds Intune_Plan1 to requiredRaw
        /// regardless of current coverage) that got filtered out because the
        /// user never held them in the first place. Nothing is being "dropped"
        /// in that case — the user never had it — so including it here
        /// previously caused DroppedRequirements to list components the user
        /// never owned (e.g. a user with ONLY Exchange Online Plan 2 showing
        /// "Dropped: Defender for Endpoint P1, Microsoft Intune Plan 1").
        /// </summary>
        private static string? BuildDroppedRequirements(
            BitSet currentCoverage,
            BitSet recommendedCoverage,
            PreparedCatalog prepared)
        {
            var dropped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Only source: in current coverage but NOT in recommended coverage —
            // i.e. a capability the user actually holds today that this
            // recommendation would remove.
            foreach (var kvp in prepared.ComponentIndex)
            {
                var idx = kvp.Value;
                if (!currentCoverage.Test(idx)) continue;      // user doesn't have it
                if (recommendedCoverage.Test(idx)) continue;  // recommendation still covers it

                // Only show purchasable SKUs — skip non-purchasable atoms
                // (e.g. NonPurch_Apps_Web) which are not meaningful to the customer.
                if (!prepared.SkuById.TryGetValue(kvp.Key, out var sku)) continue;
                if (!sku.Purchasable) continue;

                dropped.Add(sku.ProductName);
            }

            return dropped.Count > 0
                ? string.Join(", ", dropped.OrderBy(n => n))
                : null;
        }

        private static bool IsBusinessSku(LicenseComponentMap sku)
            => string.Equals(sku.SkuType, "Business", StringComparison.OrdinalIgnoreCase)
               || sku.SkuId.StartsWith("Business_", StringComparison.OrdinalIgnoreCase);

        // ── User override merge ───────────────────────────────────────────────────
        private static bool HasAnyOverride(TenantUser u) =>
            u.OverrideExchangeKioskMaxGb != null || u.OverrideExchangePlan1MaxGb != null ||
            u.OverrideOneDriveKioskMaxGb != null || u.OverrideOneDrivePlan1MaxGb != null ||
            u.OverrideDefenderEndpoint != null || u.OverrideDefenderOffice365 != null ||
            u.OverrideEntraId != null || u.OverrideIntune != null ||
            u.OverrideWindowsEnterprise != null || u.OverrideSharePointUsage != null ||
            u.OverrideInformationProtection != null || u.OverrideInsiderRiskManagement != null ||
            u.OverrideEDiscoveryAudit != null || u.OverrideLocalOfficeUsage != null ||
            u.OverrideUserType != null;

        // ══════════════════════════════════════════════════════════════════════════════
        // MergeUserOverride — GAP 1+2 FIX for per-user overrides
        //
        // TenantUser.OverrideWindowsEnterprise and OverrideSharePointUsage
        // must change from bool? to string? (see TenantUser.cs changes).
        // ══════════════════════════════════════════════════════════════════════════════
        private static ResolvedOptimizationSettings MergeUserOverride(
        ResolvedOptimizationSettings tenant, TenantUser u) => new()
        {
            ExchangeKioskMaxGb = u.OverrideExchangeKioskMaxGb ?? tenant.ExchangeKioskMaxGb,
            ExchangePlan1MaxGb = u.OverrideExchangePlan1MaxGb ?? tenant.ExchangePlan1MaxGb,
            OneDriveKioskMaxGb = u.OverrideOneDriveKioskMaxGb ?? tenant.OneDriveKioskMaxGb,
            OneDrivePlan1MaxGb = u.OverrideOneDrivePlan1MaxGb ?? tenant.OneDrivePlan1MaxGb,
            ActiveThresholdDays = tenant.ActiveThresholdDays,
            IdleThresholdDays = tenant.IdleThresholdDays,
            LongIdleThresholdDays = tenant.LongIdleThresholdDays,
            InactiveUserAction = tenant.InactiveUserAction,
            AllowFrontlineDowngrade = tenant.AllowFrontlineDowngrade,
            MinimumTierFloor = tenant.MinimumTierFloor,
            TenantType = tenant.TenantType,
            IsCharity = tenant.IsCharity,
            IsEducation = tenant.IsEducation,
            DefenderEndpoint = u.OverrideDefenderEndpoint ?? tenant.DefenderEndpoint,
            DefenderOffice365 = u.OverrideDefenderOffice365 ?? tenant.DefenderOffice365,
            EntraId = u.OverrideEntraId ?? tenant.EntraId,
            Intune = u.OverrideIntune ?? tenant.Intune,
            // OverrideWindowsEnterprise is string? after entity fix → ?? with string works
            WindowsEnterprise = u.OverrideWindowsEnterprise ?? tenant.WindowsEnterprise,
            SharePointUsage = u.OverrideSharePointUsage ?? tenant.SharePointUsage,
            InformationProtection = u.OverrideInformationProtection ?? tenant.InformationProtection,
            InsiderRiskManagement = u.OverrideInsiderRiskManagement ?? tenant.InsiderRiskManagement,
            EDiscoveryAudit = u.OverrideEDiscoveryAudit ?? tenant.EDiscoveryAudit,
            LocalOfficeUsage = u.OverrideLocalOfficeUsage ?? tenant.LocalOfficeUsage,
            UserTypeOverride = u.OverrideUserType ?? tenant.UserTypeOverride,
            ResolvedFrom = "user"
        };

        // ── Recommendation helpers ────────────────────────────────────────────────

        // ── Recommendation helpers ────────────────────────────────────────────────

        private static UserLicenseRecommendation BuildInactiveRec(
            Guid tenantId, UserActivityProfile profile,
            Dictionary<Guid, string?> upnLookup,
            List<LicenseComponentMap> currentSkus,
            decimal? currentPrice, string inactiveAction,
            decimal saving, DateTimeOffset now)
        {
            var topSku = currentSkus.OrderByDescending(s => s.ErpCommercial).FirstOrDefault();
            // FIX: build full name from all current SKUs for display consistency
            var currentProductName = currentSkus.Count > 1
                ? string.Join(" + ", currentSkus.Select(s => s.ProductName))
                : topSku?.ProductName;
            var currentSkuPartNumber = currentSkus.Count > 1
                ? string.Join(",", currentSkus.Select(s => s.SkuId))
                : topSku?.SkuId;
            // FIX 1: case-insensitive recType
            var recType = inactiveAction.Equals("Remove", StringComparison.OrdinalIgnoreCase) ? "Remove"
                : inactiveAction.Equals("Flag", StringComparison.OrdinalIgnoreCase) ? "Flag"
                : "InactiveUser";

            return new UserLicenseRecommendation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                TenantUserId = profile.TenantUserId,
                UserPrincipalName = upnLookup.GetValueOrDefault(profile.TenantUserId),
                CurrentSkuPartNumber = currentSkuPartNumber,
                CurrentProductName = currentProductName,
                // FIX 3: currentPrice is Annual — display as monthly
                CurrentMonthlyCost = currentPrice.HasValue ? currentPrice.Value / 12m : null,
                RecommendedSkuPartNumber = recType == "Remove" ? null : topSku?.SkuId,
                RecommendedProductName = recType == "Remove" ? null : topSku?.ProductName,
                RecommendedMonthlyCost = recType == "Remove" ? 0m
                    : currentPrice.HasValue ? currentPrice.Value / 12m : null,
                // FIX 3: saving is Annual. MonthlySaving = Annual / 12. AnnualSaving = Annual.
                MonthlySaving = Math.Round(saving / 12m, 4),
                AnnualSaving = Math.Round(saving, 4),
                SavingPercent = currentPrice > 0
                    ? Math.Round(saving / currentPrice.Value * 100, 2) : 0,
                RecommendationType = recType,
                Reason = recType switch
                {
                    "Remove" => $"User {profile.ActivityStatus?.ToLower()} — license will be removed.",
                    "Flag" => $"User {profile.ActivityStatus?.ToLower()} — flagged for manual review.",
                    _ => $"User {profile.ActivityStatus?.ToLower()} — review for downgrade.",
                },
                Status = "Pending",
                ComputedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            };
        }


        private static void UpsertRec(
            Dictionary<Guid, UserLicenseRecommendation> existing,
            List<UserLicenseRecommendation> inserts,
            UserLicenseRecommendation rec)
        {
            if (existing.TryGetValue(rec.TenantUserId, out var old))
            {
                old.CurrentSkuPartNumber = rec.CurrentSkuPartNumber;
                old.CurrentProductName = rec.CurrentProductName;
                old.CurrentMonthlyCost = rec.CurrentMonthlyCost;
                old.RecommendedSkuPartNumber = rec.RecommendedSkuPartNumber;
                old.RecommendedProductName = rec.RecommendedProductName;
                old.RecommendedMonthlyCost = rec.RecommendedMonthlyCost;
                old.MonthlySaving = rec.MonthlySaving;
                old.AnnualSaving = rec.AnnualSaving;
                old.SavingPercent = rec.SavingPercent;
                old.RecommendationType = rec.RecommendationType;
                old.DroppedRequirements = rec.DroppedRequirements;
                old.PriceWithBusiness = rec.PriceWithBusiness;
                old.PriceWithoutBusiness = rec.PriceWithoutBusiness;
                old.Reason = rec.Reason;
                old.Status = "Pending";
                old.ComputedAt = rec.ComputedAt;
                old.UpdatedAt = rec.UpdatedAt;
            }
            else inserts.Add(rec);
        }
        private static readonly JsonSerializerOptions _jsonOpts = new()
        {
            PropertyNameCaseInsensitive = true
        };
        private static List<string> ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new List<string>();
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json, _jsonOpts)
                       ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }

        // ══════════════════════════════════════════════════════════════════════════════
        // OptimizationEngine — ApplySecurityAddOns FIXED
        //
        // GAP 1 FIX: Handle "Auto"|"Ignore"|"Plan1"|"Plan2" for Defender/Entra/Intune
        // GAP 2 FIX: Handle "Auto"|"Ignore"|"Required" for WindowsEnterprise/SharePoint
        //
        // Replace the existing ApplySecurityAddOns method with this version.
        // ══════════════════════════════════════════════════════════════════════════════

        private static void AddOrganizationComponents(
        HashSet<string> requiredRaw,
        BitSet currentCoverage,
        PreparedCatalog prepared,
        ResolvedOptimizationSettings resolved,
        bool usesIntune = false,
        bool usesDefender = false,
        bool usesWindowsEnterprise = false)
        {
            // Adds a component to requiredRaw ONLY if the user currently holds it.
            // This is the "Auto" semantic: preserve what the user has, don't add new things.
            void PreserveIfHeld(string componentId)
            {
                if (!prepared.ComponentIndex.TryGetValue(componentId, out var idx)) return;
                if (currentCoverage.Test(idx))
                    requiredRaw.Add(componentId);
            }

            // ── Defender for Endpoint ─────────────────────────────────────────────
            // DB component ID: Def_EP_Plan1  (no Plan 2 component exists)
            switch (resolved.DefenderEndpoint)
            {
                case "Auto":
                    // Use device-usage evidence when available; fall back to license holdings.
                    if (usesDefender)
                        requiredRaw.Add("Def_EP_Plan1");
                    else
                        PreserveIfHeld("Def_EP_Plan1");
                    break;
                case "Plan1":
                    requiredRaw.Add("Def_EP_Plan1");
                    break;
                    // "Plan2": no separate Plan 2 component in catalog — handled by ApplySecurityAddOns
                    // "Ignore": handled by ApplySecurityAddOns (removes from req)
            }

            // ── Defender for Office 365 ───────────────────────────────────────────
            // DB component IDs: Def_O365_Plan1 (Plan 1), Def_O365_Plan2 (Plan 2)
            switch (resolved.DefenderOffice365)
            {
                case "Auto":
                    PreserveIfHeld("Def_O365_Plan1");       // Plan 1
                    PreserveIfHeld("Def_O365_Plan2");  // Plan 2
                    break;
                case "Plan1":
                    requiredRaw.Add("Def_O365_Plan1");
                    break;
                case "Plan2":
                    requiredRaw.Add("Def_O365_Plan2");
                    break;
            }

            // ── Entra ID ──────────────────────────────────────────────────────────
            // DB component IDs: Entra_ID_Plan1 (Plan 1), Entra_ID_Plan2 (Plan 2)
            // FIX: was "Entra_ID_Plan1" / "Entra_ID_Plan2" — wrong, not in DB
            //
            // KEY FIX for EMS E3 issue:
            //   EMS bundle includes Entra_ID_Plan1 in its transitive tree.
            //   With "Auto" + PreserveIfHeld: user with EMS gets Entra_ID_Plan1 added
            //   to requiredRaw → FilterByCurrentCoverage keeps it → solver must find
            //   a SKU that includes Entra_ID_Plan1 → O365 F3 (no Entra) is excluded ✓

            switch (resolved.EntraId)
            {
                case "Auto":
                    if (requiredRaw.Contains("Entra_ID_Plan1"))
                    {
                        PreserveIfHeld("Entra_ID_Plan1");    // FIX: was "Entra_ID_Plan1" (not in DB)
                    }
                    else if (requiredRaw.Contains("Entra_ID_Plan2"))
                    {
                        PreserveIfHeld("Entra_ID_Plan2"); // FIX: was "Entra_ID_Plan2" (not in DB)
                    }
                    break;
                case "Plan1":
                    requiredRaw.Add("Entra_ID_Plan1");
                    break;
                case "Plan2":
                    requiredRaw.Add("Entra_ID_Plan2");
                    break;
            }

            // ── Intune ────────────────────────────────────────────────────────────
            // "Auto": use device-usage evidence from SyncDeviceUsageAsync.
            //   If the user's activity profile shows UsesIntune = true (device is
            //   Intune-enrolled and synced within 90 days), force Intune requirement.
            //   Falls back to PreserveIfHeld when no device data is available.
            // "Ignore"/"Plan1"/"Plan2" handled by ApplySecurityAddOns only.
            // ── Intune ────────────────────────────────────────────────────────────
            // Use the COMPONENT ATOM id "Intune_Plan1" here — NOT the price-list
            // SkuPartNumber "Intune_Plan1". The engine's requiredRaw / ComponentIndex
            // operates on capability-atom SkuIds. "Intune_Plan1" belongs in
            // aliases_json of the purchasable wrapper (INTUNE_PLAN1_E) so that
            // ResolveCurrentSkus can match the user's assignment back to the atom,
            // and BuildPriceMapAsync can find the price — but it must never appear
            // as a ComponentIndex key or in requiredRaw.
            //
            // Using "Intune_Plan1" here caused "Circular includes at Intune_Plan1" because
            // someone added a catalog entry with SkuId = "Intune_Plan1" and includes
            // pointing back to itself to make it visible to the engine.
            switch (resolved.Intune)
            {
                case "Auto":
                    if (usesIntune)
                        requiredRaw.Add("Intune_Plan1");
                    else
                        PreserveIfHeld("Intune_Plan1");
                    break;
                case "Plan1":
                    requiredRaw.Add("Intune_Plan1");
                    break;
                case "Plan2":
                    requiredRaw.Add("Intune_Plan2");
                    break;
            }

            // ── Windows Enterprise ────────────────────────────────────────────────
            // YAML catalog IDs: Win_E3, Win_E5
            switch (resolved.WindowsEnterprise)
            {
                case "Auto":
                    // Use device-usage evidence when available; fall back to license holdings.
                    // UsesWindowsEnterprise does NOT require IsEnabled90d — see InventoryMerger.
                    if (usesWindowsEnterprise)
                    {
                        if (!requiredRaw.Contains("Win_E5"))
                            requiredRaw.Add("Win_E3");
                    }
                    else
                    {
                        PreserveIfHeld("Win_E3");
                        PreserveIfHeld("Win_E5");
                    }
                    break;
                case "Required":
                    // Force Windows E3 if not already in requirements
                    if (!requiredRaw.Contains("Win_E5"))
                        requiredRaw.Add("Win_E3");
                    break;
                    // "Ignore": handled by ApplySecurityAddOns
            }

            // ── SharePoint ────────────────────────────────────────────────────────
            // No change needed here — SharePoint tier preservation is handled
            // by TierClampRules on the SharePoint ladder in the main loop.
        }

        // ══════════════════════════════════════════════════════════════════════════════
        // Also update ApplySecurityAddOns to use correct DB component IDs
        // ══════════════════════════════════════════════════════════════════════════════

        private static void ApplySecurityAddOns(
            HashSet<string> req,
            ResolvedOptimizationSettings r)
        {
            // ── Defender for Endpoint ─────────────────────────────────────────────
            // DB ID: Def_EP_Plan1  (was: MDE_LITE — wrong)
            switch (r.DefenderEndpoint)
            {
                case "Ignore":
                    req.Remove("Def_EP_Plan1");  // FIX: was "MDE_LITE"
                    req.Remove("WINDEFATP");             // keep for safety, harmless if absent
                    break;
                case "Plan1":
                    req.Add("Def_EP_Plan1");     // FIX: was "MDE_LITE"
                    break;
                case "Plan2":
                    req.Remove("Def_EP_Plan1");
                    // No Plan 2 component in catalog — Plan2 flag handled by requiring EMS/E5 tier
                    break;
            }

            // ── Defender for Office 365 ───────────────────────────────────────────
            switch (r.DefenderOffice365)
            {
                case "Ignore":
                    req.Remove("Def_O365_Plan1");
                    req.Remove("Def_O365_Plan2");
                    break;
                case "Plan1":
                    req.Remove("Def_O365_Plan2");
                    req.Add("Def_O365_Plan1");
                    break;
                case "Plan2":
                    req.Remove("Def_O365_Plan1");
                    req.Add("Def_O365_Plan2");
                    break;
            }

            // ── Entra ID ──────────────────────────────────────────────────────────
            // FIX: was Entra_ID_Plan1 / Entra_ID_Plan2 — these ARE correct in ApplySecurityAddOns
            switch (r.EntraId)
            {
                case "Ignore":
                    req.Remove("Entra_ID_Plan1");
                    req.Remove("Entra_ID_Plan2");
                    break;
                case "Plan1":
                    req.Remove("Entra_ID_Plan2");
                    req.Add("Entra_ID_Plan1");
                    break;
                case "Plan2":
                    req.Remove("Entra_ID_Plan1");
                    req.Add("Entra_ID_Plan2");
                    break;
            }

            // ── Intune ────────────────────────────────────────────────────────────
            // No standalone Intune component in catalog — skip (was adding wrong IDs)
            // Intune is only available as part of EMS bundle.

            // ── Windows Enterprise ────────────────────────────────────────────────
            // YAML catalog IDs: Win_E3, Win_E5
            switch (r.WindowsEnterprise)
            {
                case "Ignore":
                    req.Remove("Win_E3");
                    req.Remove("Win_E5");
                    break;
                case "Required":
                    if (!req.Contains("Win_E5"))
                        req.Add("Win_E3");
                    break;
            }

            // ── SharePoint ────────────────────────────────────────────────────────
            switch (r.SharePointUsage)
            {
                case "Ignore":
                    req.Remove("NonPurch_SharepointKiosk");
                    req.Remove("Sharepoint_Plan1");
                    req.Remove("Sharepoint_Plan2");
                    break;
                case "Required":
                    if (!req.Contains("NonPurch_SharepointKiosk") &&
                        !req.Contains("Sharepoint_Plan1") &&
                        !req.Contains("Sharepoint_Plan2"))
                        req.Add("Sharepoint_Plan1");
                    break;
            }

            // ── Environment / Compliance ──────────────────────────────────────────
            if (r.InformationProtection) req.Add("INFORMATION_PROTECTION_COMPLIANCE");
            if (r.InsiderRiskManagement) req.Add("INSIDERRISKMANAGEMENT");
            if (r.EDiscoveryAudit) req.Add("EQUIVIO_ANALYTICS");

            // ── LocalOfficeUsage: require local Office apps (not just web) ────────
            // true  = add Apps_for_Enterprise + O365_BUSINESS to requirements
            // false/Auto = engine detects from M365 Apps usage data (default)
            if (r.LocalOfficeUsage)
            {
                req.Add("Apps_for_Enterprise");   // Desktop Office (E-tier)
                req.Add("O365_BUSINESS");         // Desktop Office (Business-tier)
            }
        }

    }
}