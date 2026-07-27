using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
{
    public class OptimizationEngine : IOptimizationEngine
    {
        private readonly LicenseDbContext _context;
        private readonly IPricingService _pricing;
        private readonly IOptimizationSettingsService _settings;
        private readonly ILogger<OptimizationEngine> _logger;

        public OptimizationEngine(
            LicenseDbContext context,
            IPricingService pricing,
            IOptimizationSettingsService settings,
            ILogger<OptimizationEngine> logger)
        {
            _context = context;
            _pricing = pricing;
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
                "Steps 3-5 — OptimizationEngine starting for tenant {TenantId}", tenantId);

            var now = DateTimeOffset.UtcNow;
            var resolved = await _settings.ResolveAsync(tenantId, resellerId);

            // ── Load catalog ──────────────────────────────────────────────────────
            var catalog = await _context.LicenseComponentMaps
                .Where(c => c.IsActive)
                .ToListAsync();
            var resolver = new CatalogResolver(catalog);

            // Coverage map: sku_id → transitive component set (including self)
            var coverageMap = catalog.ToDictionary(
                s => s.SkuId,
                s => resolver.GetAllIncludes(s.SkuId)
                             .Append(s.SkuId)
                             .ToHashSet(StringComparer.OrdinalIgnoreCase));

            // All known catalog component IDs — used by RequiredCoverageFilter
            var allCatalogComponentIds = new HashSet<string>(
                catalog.Select(c => c.SkuId),
                StringComparer.OrdinalIgnoreCase);

            // ── Detect tenant segment (Commercial / Charity) ──────────────────────
            // Future: load from tenant settings. For now resolved.TenantSegment is
            // always "Commercial" unless explicitly set.
            var tenantSegment = resolved.TenantType ?? "Commercial";

            // ── Price list lookup ─────────────────────────────────────────────────
            var activePriceItems = await _context.PriceListItems
                .Include(p => p.PriceList)
                .Where(p =>
                    p.CurrencyCode == currencyCode &&
                    p.PriceList.CountryCode == countryCode &&
                    p.PriceList.IsActive)
                .ToListAsync();

            // (b) product_name → price
            var productNameToPrice = activePriceItems
                .Where(p => !string.IsNullOrWhiteSpace(p.ProductName))
                .GroupBy(p => NormalizeName(p.ProductName))
                .ToDictionary(g => g.Key, g => SelectSegmentPrice(g, tenantSegment));

            // (c)+(d) sku_part_number → price
            // pli.sku_part_number = lcm.sku_id (set by seeder) AND may equal lcm.product_name
            var skuPartNumberToPrice = activePriceItems
                .Where(p => !string.IsNullOrWhiteSpace(p.SkuPartNumber))
                .GroupBy(p => NormalizeName(p.SkuPartNumber))
                .ToDictionary(g => g.Key, g => SelectSegmentPrice(g, tenantSegment));

            // priceMap: lcm.sku_id → resolved price
            var priceMap = await BuildPriceMapAsync(
                catalog, tenantId, resellerId, countryCode, currencyCode,
                productNameToPrice, skuPartNumberToPrice, tenantSegment);

            // Warn on unpriced purchasable SKUs
            var unpricedSkus = catalog
                .Where(s => s.Purchasable && !priceMap.ContainsKey(s.SkuId))
                .Select(s => s.SkuId).ToList();
            if (unpricedSkus.Count > 0)
                _logger.LogWarning(
                    "OptimizationEngine: {Count} purchasable SKUs have no price " +
                    "(excluded from recommendations): {SkuIds}",
                    unpricedSkus.Count, string.Join(", ", unpricedSkus));

            // ── Load user data ────────────────────────────────────────────────────
            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToListAsync();

            var upnLookup = await _context.TenantUsers
                .Where(u => u.TenantId == tenantId)
                .Select(u => new { u.Id, u.UserPrincipalName })
                .ToDictionaryAsync(u => u.Id, u => u.UserPrincipalName);

            var assignments = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId && a.AssignmentStatus == "Active")
                .ToListAsync();

            var assignmentsByUser = assignments
                .GroupBy(a => a.TenantUserId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var existingRecs = await _context.UserLicenseRecommendations
                .Where(r => r.TenantId == tenantId)
                .ToDictionaryAsync(r => r.TenantUserId);

            // ── GUID → price bridge (tenant_license_overviews) ───────────────────
            // Resolves the live price for a user's current SKU by its Graph GUID,
            // matching against price_list_items via the same 4-level waterfall.
            var licenseOverviews = await _context.TenantLicenseOverviews
                .Where(o => o.TenantId == tenantId)
                .ToListAsync();

            var guidToPrice = licenseOverviews
                .GroupBy(o => o.SkuId.ToLowerInvariant())
                .ToDictionary(g => g.Key, g =>
                {
                    var o = g.First();

                    // (c) product_name → pli.sku_part_number
                    if (!string.IsNullOrWhiteSpace(o.ProductName) &&
                        skuPartNumberToPrice.TryGetValue(NormalizeName(o.ProductName), out var p2))
                        return (decimal?)p2;

                    // (b) product_name → pli.product_name
                    if (!string.IsNullOrWhiteSpace(o.ProductName) &&
                        productNameToPrice.TryGetValue(NormalizeName(o.ProductName), out var p1))
                        return (decimal?)p1;
                    
                    // (d) sku_part_number → pli.sku_part_number (underscore-normalised)
                    if (!string.IsNullOrWhiteSpace(o.SkuPartNumber) &&
                        skuPartNumberToPrice.TryGetValue(
                            NormalizeName(o.SkuPartNumber.Replace('_', ' ')), out var p3))
                        return (decimal?)p3;
                    // (d2) sku_part_number → pli.product_name (legacy)
                    if (!string.IsNullOrWhiteSpace(o.SkuPartNumber) &&
                        productNameToPrice.TryGetValue(
                            NormalizeName(o.SkuPartNumber.Replace('_', ' ')), out var p4))
                        return (decimal?)p4;
                    return (decimal?)null;
                });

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

                var userAssignments = assignmentsByUser.GetValueOrDefault(profile.TenantUserId, new());

                // Current top SKU and price
                var currentTopSku = ResolveCurrentTopSku(userAssignments, catalog);
                var currentPrice = ResolveCurrentPrice(
                    currentTopSku, userAssignments, guidToPrice, priceMap);

                if (currentPrice.HasValue)
                    totalCurrentSpend += currentPrice.Value;

                // Current coverage (transitive component set from assigned SKUs)
                var currentCoverage = BuildCurrentCoverage(userAssignments, catalog, resolver);

                // ── Inactive / Blocked / LongIdle users ───────────────────────────
                var activityStatus = profile.ActivityStatus ?? "";
                bool isInactive =
                    activityStatus.Equals("Inactive", StringComparison.OrdinalIgnoreCase) ||
                    activityStatus.Equals("LongIdle", StringComparison.OrdinalIgnoreCase) ||
                    activityStatus.Equals("Blocked", StringComparison.OrdinalIgnoreCase);

                if (isInactive)
                {
                    inactiveUsers++;
                    var recType = resolved.InactiveUserAction switch
                    {
                        "Remove" => "Remove",
                        "Flag" => "Flag",
                        _ => "InactiveUser"
                    };
                    var inactiveSaving = recType == "Remove" ? (currentPrice ?? 0m) : 0m;
                    if (inactiveSaving > 0) usersWithSavings++;
                    totalMonthlySaving += inactiveSaving;

                    UpsertRecommendation(existingRecs, inserts, new UserLicenseRecommendation
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        TenantUserId = profile.TenantUserId,
                        UserPrincipalName = upnLookup.GetValueOrDefault(profile.TenantUserId),
                        CurrentSkuPartNumber = currentTopSku?.SkuId,
                        CurrentProductName = currentTopSku?.ProductName
                                                   ?? userAssignments.FirstOrDefault()?.ProductName,
                        CurrentMonthlyCost = currentPrice,
                        RecommendedSkuPartNumber = recType == "Remove" ? null : currentTopSku?.SkuId,
                        RecommendedProductName = recType == "Remove" ? null : currentTopSku?.ProductName,
                        RecommendedMonthlyCost = recType == "Remove" ? 0m : currentPrice,
                        MonthlySaving = inactiveSaving,
                        AnnualSaving = inactiveSaving * 12,
                        SavingPercent = currentPrice > 0
                            ? Math.Round(inactiveSaving / currentPrice.Value * 100, 2) : 0,
                        RecommendationType = recType,
                        DroppedRequirements = null,
                        PriceWithBusiness = null,
                        PriceWithoutBusiness = null,
                        Reason = $"User {activityStatus.ToLower()} — " +
                                                   $"{resolved.InactiveUserAction} action.",
                        Status = "Pending",
                        ComputedAt = now,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                    continue;
                }

                // ── STEP 3: Build required components ─────────────────────────────
                var requiredRaw = RequiredComponentBuilder.Build(profile);

                // Tier clamp ladders — never require a lower tier than user has now
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                    "EXCHANGEDESKLESS", "EXCHANGESTANDARD", "EXCHANGEENTERPRISE");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                    "NonPurch_OneDriveKiosk", "WACONEDRIVESTANDARD", "WACONEDRIVEENTERPRISE");
                TierClampRules.ClampIfPresent(requiredRaw, currentCoverage,
                    "NonPurch_SharepointKiosk", "SHAREPOINTSTANDARD", "SHAREPOINTENTERPRISE");

                // Archive: only require if user currently has it
                if (requiredRaw.Contains("EXCHANGEARCHIVE_ADDON") &&
                    !currentCoverage.Contains("EXCHANGEARCHIVE_ADDON"))
                    requiredRaw.Remove("EXCHANGEARCHIVE_ADDON");

                // Coverage filter: drop requirements never licensed to this user
                var requiredFinal = RequiredCoverageFilter.FilterByCurrentCoverage(
                    allCatalogComponentIds,
                    currentCoverage,
                    requiredRaw,
                    out var droppedRequired);

                // ── STEP 4a: cheapest with Business SKUs ──────────────────────────
                var resultWith = resolver.FindCheapest(
                    requiredFinal, priceMap,
                    allowFrontline: resolved.AllowFrontlineDowngrade,
                    minimumTierFloor: resolved.MinimumTierFloor,
                    segment: profile.Segment ?? "Commercial",
                    allowBusiness: true);

                // ── STEP 4b: cheapest Enterprise-only (no Business tier) ──────────
                var resultWithout = resolver.FindCheapest(
                    requiredFinal, priceMap,
                    allowFrontline: resolved.AllowFrontlineDowngrade,
                    minimumTierFloor: resolved.MinimumTierFloor,
                    segment: profile.Segment ?? "Commercial",
                    allowBusiness: false);

                var bestSkus = resultWith.SelectedSkus;
                var bestPrice = resultWith.TotalPrice;

                // ── Block upgrades: never recommend a suite/bundle when user only
                //    has a standalone component (e.g. EXCHANGESTANDARD → BusinessBasic bundle).
                //    A recommendation is an upgrade if the recommended SKU is a Suite or
                //    Business bundle but the user's current top SKU is a Component.
                //    In that case fall back to the Enterprise-only result.
                if (bestSkus.Count > 0 &&
                    currentTopSku != null &&
                    currentTopSku.SkuType == "Component" &&
                    bestSkus.Any(s => s.SkuType == "Business" || s.SkuType == "Suite" || s.SkuType == "Bundle"))
                {
                    // Re-evaluate with the Enterprise-only result — keeps same component tier
                    bestSkus = resultWithout.SelectedSkus;
                    bestPrice = resultWithout.TotalPrice;
                }

                // ── STEP 5: Savings calculation ───────────────────────────────────
                var saving = currentPrice.HasValue && bestPrice < decimal.MaxValue
                    ? Math.Max(0m, currentPrice.Value - bestPrice)
                    : 0m;

                var currentSkuIds = new HashSet<string>(
                    currentTopSku != null ? new[] { currentTopSku.SkuId } : Array.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);
                var recommendedSkuIds = new HashSet<string>(
                    bestSkus.Select(s => s.SkuId),
                    StringComparer.OrdinalIgnoreCase);

                string recType2, reason;

                if (bestSkus.Count == 0 || bestPrice >= decimal.MaxValue)
                {
                    recType2 = "NoChange";
                    reason = "No valid candidate found — keeping current licence.";
                    // Force saving to zero — no recommendation possible
                    saving = 0m;
                }
                else if (currentSkuIds.SetEquals(recommendedSkuIds) || saving <= 0)
                {
                    recType2 = "AlreadyOptimal";
                    reason = $"{currentTopSku?.ProductName ?? "Current licence"} is already optimal.";
                    saving = 0m;   // ensure zero — never show negative or phantom savings
                    alreadyOptimal++;
                }
                else
                {
                    recType2 = "Downgrade";
                    var recNames = string.Join(" + ", bestSkus.Select(s => s.ProductName));
                    reason = $"Needs: {string.Join(", ", requiredFinal)}. " +
                             $"Recommend: {recNames}. " +
                             $"Saving: {saving:F2} {currencyCode}/month.";
                    if (droppedRequired.Length > 0)
                        reason += $" Dropped (not in coverage): {string.Join(", ", droppedRequired)}.";
                    downgradeCandidates++;
                    usersWithSavings++;
                }

                totalMonthlySaving += saving;

                var recSku = bestSkus.FirstOrDefault();

                UpsertRecommendation(existingRecs, inserts, new UserLicenseRecommendation
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    TenantUserId = profile.TenantUserId,
                    UserPrincipalName = upnLookup.GetValueOrDefault(profile.TenantUserId),
                    CurrentSkuPartNumber = currentTopSku?.SkuId,
                    CurrentProductName = currentTopSku?.ProductName
                                               ?? userAssignments.FirstOrDefault()?.ProductName,
                    CurrentMonthlyCost = currentPrice,
                    RecommendedSkuPartNumber = recSku?.SkuId ?? currentTopSku?.SkuId,
                    RecommendedProductName = recSku != null
                        ? string.Join(" + ", bestSkus.Select(s => s.ProductName))
                        : currentTopSku?.ProductName,
                    // NoChange / AlreadyOptimal: recommended cost = current cost, saving = 0
                    RecommendedMonthlyCost = (recType2 == "NoChange" || recType2 == "AlreadyOptimal")
                        ? currentPrice
                        : bestPrice < decimal.MaxValue ? bestPrice : currentPrice,
                    MonthlySaving = Math.Round(saving, 4),
                    AnnualSaving = Math.Round(saving * 12, 4),
                    SavingPercent = (recType2 == "NoChange" || recType2 == "AlreadyOptimal")
                        ? 0m
                        : currentPrice > 0
                            ? Math.Round(saving / currentPrice.Value * 100, 2) : 0,
                    RecommendationType = recType2,
                    DroppedRequirements = droppedRequired.Length > 0
                        ? string.Join(", ", droppedRequired) : null,
                    PriceWithBusiness = resultWith.TotalPrice < decimal.MaxValue
                        ? resultWith.TotalPrice : null,
                    PriceWithoutBusiness = resultWithout.TotalPrice < decimal.MaxValue
                        ? resultWithout.TotalPrice : null,
                    Reason = reason,
                    Status = "Pending",
                    ComputedAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            if (inserts.Count > 0)
                _context.UserLicenseRecommendations.AddRange(inserts);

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
            summary.TotalMonthlySaving = Math.Round(totalMonthlySaving, 2);
            summary.TotalAnnualSaving = Math.Round(totalMonthlySaving * 12, 2);
            summary.CurrentMonthlySpend = Math.Round(totalCurrentSpend, 2);
            summary.SavingPercent = totalCurrentSpend > 0
                ? Math.Round(totalMonthlySaving / totalCurrentSpend * 100, 2) : 0;
            summary.ComputedAt = now;
            summary.UpdatedAt = now;

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Steps 3-5 complete — Tenant {TenantId}: {Total} users, {Savings} with savings, " +
                "{Monthly:F2} {Currency}/month ({Pct:F1}%)",
                tenantId, totalAnalyzed, usersWithSavings,
                summary.TotalMonthlySaving, currencyCode, summary.SavingPercent);

            return summary;
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        // Build the transitive component coverage set for a user's current assignments
        private static HashSet<string> BuildCurrentCoverage(
            List<UserLicenseAssignment> assignments,
            List<LicenseComponentMap> catalog,
            CatalogResolver resolver)
        {
            var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in assignments)
            {
                var entry = ResolveCatalogEntry(a, catalog);
                if (entry == null) continue;
                covered.Add(entry.SkuId);
                foreach (var inc in resolver.GetAllIncludes(entry.SkuId))
                    covered.Add(inc);
            }
            return covered;
        }

        // Find the highest-value purchasable SKU in the user's current assignments
        private static LicenseComponentMap? ResolveCurrentTopSku(
            List<UserLicenseAssignment> assignments,
            List<LicenseComponentMap> catalog) =>
            assignments
                .Select(a => ResolveCatalogEntry(a, catalog))
                .Where(c => c?.Purchasable == true)
                .OrderByDescending(c => c!.ErpCommercial)
                .FirstOrDefault();

        // Match a license assignment to a catalog entry:
        //   1. SkuPartNumber = lcm.sku_id            (Partner Center string ID)
        //   2. SkuPartNumber normalised = lcm.sku_id  (underscore/space variants)
        //   3. ProductName  = lcm.product_name        (display name)
        private static LicenseComponentMap? ResolveCatalogEntry(
            UserLicenseAssignment assignment,
            List<LicenseComponentMap> catalog)
        {
            // 1. Exact sku_id match (sku_part_number = lcm.sku_id set by seeder)
            var match = catalog.FirstOrDefault(c =>
                string.Equals(c.SkuId, assignment.SkuPartNumber,
                    StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // 2. Product name match
            if (!string.IsNullOrWhiteSpace(assignment.ProductName))
                match = catalog.FirstOrDefault(c =>
                    string.Equals(c.ProductName, assignment.ProductName,
                        StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;

            // 3. aliases_json match — check if assignment.SkuPartNumber is in aliases
            if (!string.IsNullOrWhiteSpace(assignment.SkuPartNumber))
                match = catalog.FirstOrDefault(c =>
                    c.AliasesJson != null &&
                    c.AliasesJson.Contains(
                        $"\"{assignment.SkuPartNumber}\"",
                        StringComparison.OrdinalIgnoreCase));
            return match;
        }

        // Resolve current price (3-level):
        //   1. GUID → price list (via guidToPrice bridge)
        //   2. catalog SkuId → priceMap
        //   3. lcm.erp_commercial
        private static decimal? ResolveCurrentPrice(
            LicenseComponentMap? topSku,
            List<UserLicenseAssignment> assignments,
            Dictionary<string, decimal?> guidToPrice,
            Dictionary<string, decimal> priceMap)
        {
            if (topSku == null && assignments.Count == 0) return null;

            // 1. GUID match via tenant_license_overviews
            var match = assignments.FirstOrDefault(a =>
                topSku != null && (
                    //(a.ProductName != null && NormalizeName(a.ProductName) == NormalizeName(topSku.ProductName)) ||
                    string.Equals(a.SkuPartNumber, topSku.SkuId, StringComparison.OrdinalIgnoreCase)
                ));

            if (match != null)
            {
                var key = match.SkuId?.ToLowerInvariant() ?? "";
                if (guidToPrice.TryGetValue(key, out var gp) && gp.HasValue)
                    return gp.Value;
            }

            // 2. priceMap (BuildPriceMapAsync waterfall result)
            if (topSku != null && priceMap.TryGetValue(topSku.SkuId, out var cp))
                return cp;

            // 3. ERP fallback
            if (topSku?.ErpCommercial > 0)
                return topSku.ErpCommercial;

            return null;
        }

        // Build priceMap: lcm.sku_id → effective price (5-level waterfall)
        private async Task<Dictionary<string, decimal>> BuildPriceMapAsync(
            List<LicenseComponentMap> catalog,
            Guid tenantId,
            Guid resellerId,
            string countryCode,
            string currencyCode,
            Dictionary<string, decimal> productNameToPrice,
            Dictionary<string, decimal> skuPartNumberToPrice,
            string segment = "Commercial")
        {
            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            foreach (var sku in catalog.Where(s => s.Purchasable))
            {
                // (a) Tenant/reseller override
                var overridePrice = await _pricing.GetEffectivePriceAsync(
                    tenantId, resellerId, sku.SkuId, countryCode, currencyCode);
                if (overridePrice != null)
                { map[sku.SkuId] = overridePrice.EffectivePrice; continue; }

                // (b) pli.product_name = lcm.product_name
                if (productNameToPrice.TryGetValue(NormalizeName(sku.ProductName), out var pb) && pb > 0)
                { map[sku.SkuId] = pb; continue; }

                // (c) pli.sku_part_number = lcm.product_name
                if (skuPartNumberToPrice.TryGetValue(NormalizeName(sku.ProductName), out var pc) && pc > 0)
                { map[sku.SkuId] = pc; continue; }

                // (d) pli.sku_part_number = lcm.sku_id (seeder sets pli.sku_part_number = lcm.sku_id)
                if (skuPartNumberToPrice.TryGetValue(NormalizeName(sku.SkuId), out var pd) && pd > 0)
                { map[sku.SkuId] = pd; continue; }

                // (e) ERP fallback — charity price for Charity/Nonprofit segment
                var erpPrice = segment.Equals("Charity", StringComparison.OrdinalIgnoreCase) &&
                               sku.ErpCharity.HasValue && sku.ErpCharity > 0
                    ? sku.ErpCharity.Value
                    : sku.ErpCommercial;
                // Only add to priceMap if price is positive — SKUs with erp_commercial=0
                // are catalog-only entries (EEA no-Teams variants) with no standalone price.
                // Admitting them at price=0 would let the solver pick them as "free" upgrades.
                if (erpPrice > 0)
                    map[sku.SkuId] = erpPrice;
            }

            return map;
        }

        // Select the best price from a group of pli rows for the given segment
        private static decimal SelectSegmentPrice(
            IGrouping<string, PriceListItem> group,
            string segment)
        {
            // Prefer exact segment match, then any price
            var segmentRows = group
                .Where(p => p.Segment != null &&
                            p.Segment.Equals(segment, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (segmentRows.Count > 0)
                return segmentRows.Min(p => p.ListPrice);
            return group.Min(p => p.ListPrice);
        }

        private static string NormalizeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            return System.Text.RegularExpressions.Regex
                .Replace(name.ToLowerInvariant().Trim(), @"[^a-z0-9 ]", "")
                .Replace("  ", " ");
        }

        private static void UpsertRecommendation(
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
    }
}
