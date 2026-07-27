using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;

namespace LPCS.LicenseService.Services
{
    public class PricingService : IPricingService
    {
        private readonly LicenseDbContext _context;
        private readonly ILogger<PricingService> _logger;

        public PricingService(LicenseDbContext context, ILogger<PricingService> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GetEffectivePriceAsync
        // Resolves the three-level pricing hierarchy for a single SKU.
        //
        // Step 1 — Tenant override?  → use it (highest priority)
        // Step 2 — Reseller override? → use it
        // Step 3 — Super Admin base price from active PriceList → use list_price
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<EffectivePriceResult?> GetEffectivePriceAsync(
            Guid tenantId,
            Guid resellerId,
            string skuId,
            string countryCode = "NL",
            string currencyCode = "EUR")
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            // ── Load base price from price_list_items (Partner Center import) ────
            //
            // KEY: price_list_items.sku_id = Partner Center format  (cfq7ttc0lflx/0001)
            //      license_component_map.sku_id = internal format    (M365_E3)
            //      license_component_map.aliases_json = ["cfq7ttc0lflx/0001", ...]
            //
            // Bridge: look up the catalog entry first to get the Partner Center alias,
            // then query price_list_items using that alias as the sku_id.
            PriceListItem? baseItem = null;

            // Step A — if alias lookup failed, try direct sku_id match as fallback
            //          (handles case where price sheet was imported with internal IDs)
            if (baseItem is null)
            {
                baseItem = await _context.PriceListItems
                    .Include(i => i.PriceList)
                    .Where(i =>
                        i.SkuId == skuId &&
                        i.CurrencyCode == currencyCode &&
                        i.PriceList.CountryCode == countryCode &&
                        i.PriceList.IsActive)
                    .OrderByDescending(i => i.PriceList.EffectiveDate)
                    .FirstOrDefaultAsync();
            }

            
            EffectivePriceResult result;

            if (baseItem is null)
            {
                // Step B — find catalog entry for this internal skuId to get PC alias
                var catalogEntry = await _context.LicenseComponentMaps
                    .FirstOrDefaultAsync(c => c.SkuId == skuId && c.IsActive);

                if (catalogEntry?.AliasesJson is not null)
                {
                    // Parse aliases — first entry is always the Partner Center productId/skuId
                    var aliases = System.Text.Json.JsonSerializer
                        .Deserialize<List<string>>(catalogEntry.AliasesJson)
                        ?? new List<string>();

                    // Step C — find price_list_items row whose sku_id matches any alias
                    if (aliases.Count > 0)
                    {
                        baseItem = await _context.PriceListItems
                            .Include(i => i.PriceList)
                            .Where(i =>
                                aliases.Contains(i.SkuId) &&
                                i.CurrencyCode == currencyCode &&
                                i.PriceList.CountryCode == countryCode &&
                                i.PriceList.IsActive)
                            .OrderByDescending(i => i.PriceList.EffectiveDate)
                            .FirstOrDefaultAsync();
                    }
                }


                // ── Fallback: use erp_commercial from catalog (license_component_map) ─
                // catalogEntry was already loaded above during alias resolution.
                // Re-query only if it wasn't loaded (direct sku_id path taken).
                catalogEntry ??= await _context.LicenseComponentMaps
                    .FirstOrDefaultAsync(c => c.SkuId == skuId && c.IsActive);

                if (catalogEntry is null)
                {
                    _logger.LogWarning(
                        "No base price found for SKU {SkuId} in {Country}/{Currency} " +
                        "and no catalog fallback entry exists.",
                        skuId, countryCode, currencyCode);
                    return null;
                }

                _logger.LogDebug(
                    "Using catalog ERP fallback for SKU {SkuId} — {Price} EUR " +
                    "(no matching price_list_items row for {Country}/{Currency}). " +
                    "Import a Partner Center price sheet to use live prices.",
                    skuId, catalogEntry.ErpCommercial, countryCode, currencyCode);

                result = new EffectivePriceResult
                {
                    SkuId = catalogEntry.SkuId,
                    SkuPartNumber = catalogEntry.SkuId,
                    ProductName = catalogEntry.ProductName,
                    ListPrice = catalogEntry.ErpCommercial,
                    EffectivePrice = catalogEntry.ErpCommercial,
                    CurrencyCode = "EUR",
                    PricingLevel = PricingLevel.SuperAdmin,
                };
            }
            else
            {
                result = new EffectivePriceResult
                {
                    SkuId = baseItem.SkuId,
                    SkuPartNumber = baseItem.SkuPartNumber,
                    ProductName = baseItem.ProductName,
                    ListPrice = baseItem.ListPrice,
                    EffectivePrice = baseItem.ListPrice,
                    CurrencyCode = baseItem.CurrencyCode,
                    PricingLevel = PricingLevel.SuperAdmin,
                };
            }

            // ── Step 0.5: Super Admin platform override ───────────────────────────
            // Sits above PriceList import price but below reseller and tenant overrides.
            // Is NEVER modified by price sheet imports — protected from Partner Center updates.
            var superAdminOverride = await _context.SuperAdminPricingOverrides
                .FirstOrDefaultAsync(s =>
                    s.SkuId == skuId &&
                    s.IsActive &&
                    s.CurrencyCode == (baseItem.CurrencyCode ?? "EUR"));

            if (superAdminOverride is null && baseItem is not null)
            {
                // Also try currency-relaxed match for cross-currency setups
                superAdminOverride = await _context.SuperAdminPricingOverrides
                    .FirstOrDefaultAsync(s => s.SkuId == skuId && s.IsActive);
            }

            if (superAdminOverride is not null)
            {
                result.ListPrice = superAdminOverride.OverridePrice;
                result.EffectivePrice = superAdminOverride.OverridePrice;
                result.CurrencyCode = superAdminOverride.CurrencyCode;
                result.PricingLevel = PricingLevel.SuperAdmin;
                result.PriceSourceLevel = "SuperAdminOverride";

                _logger.LogDebug(
                    "SuperAdmin override applied — SKU {SkuId}, Price {Price} {Currency} " +
                    "(PriceList value was {ListPrice})",
                    skuId, superAdminOverride.OverridePrice, superAdminOverride.CurrencyCode,
                    baseItem?.ListPrice ?? 0);
            }

            // ── Step 1: Tenant override (highest priority) ────────────────────────
            var tenantOverride = await _context.TenantPricingOverrides
                .Where(t =>
                    t.TenantId == tenantId &&
                    t.SkuId == skuId &&
                    t.IsActive &&
                    (t.ValidFrom == null || t.ValidFrom <= today) &&
                    (t.ValidTo == null || t.ValidTo >= today))
                .FirstOrDefaultAsync();

            if (tenantOverride is not null)
            {
                // Discount is always off the current effective list price (SA override if set, else PriceList)
                ApplyOverride(result, tenantOverride.FixedPrice, tenantOverride.DiscountPercent, result.ListPrice);
                result.PricingLevel = PricingLevel.Tenant;

                _logger.LogDebug(
                    "Tenant override applied — SKU {SkuId}, TenantId {TenantId}, " +
                    "EffectivePrice {Price} {Currency}",
                    skuId, tenantId, result.EffectivePrice, result.CurrencyCode);

                return result;
            }

            // ── Step 2: Reseller override ─────────────────────────────────────────
            var resellerOverride = await _context.ResellerPricingOverrides
                .Where(r =>
                    r.ResellerId == resellerId &&
                    r.SkuId == skuId &&
                    r.IsActive &&
                    (r.ValidFrom == null || r.ValidFrom <= today) &&
                    (r.ValidTo == null || r.ValidTo >= today))
                .FirstOrDefaultAsync();

            if (resellerOverride is not null)
            {
                ApplyOverride(result, resellerOverride.FixedPrice, resellerOverride.DiscountPercent, result.ListPrice);
                result.PricingLevel = PricingLevel.Reseller;

                _logger.LogDebug(
                    "Reseller override applied — SKU {SkuId}, ResellerId {ResellerId}, " +
                    "EffectivePrice {Price} {Currency}",
                    skuId, resellerId, result.EffectivePrice, result.CurrencyCode);

                return result;
            }

            // ── Step 3: Super Admin base price (fallback) ─────────────────────────
            _logger.LogDebug(
                "Base price applied — SKU {SkuId}, ListPrice {Price} {Currency}",
                skuId, result.ListPrice, result.CurrencyCode);

            return result;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GetEffectivePricesForTenantAsync
        // Resolves prices for all SKUs currently assigned to the tenant.
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<List<EffectivePriceResult>> GetEffectivePricesForTenantAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "US",
            string currencyCode = "EUR")
        {
            // Get all distinct SKUs assigned to users in this tenant
            var skuIds = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId)
                .Select(a => a.SkuId)
                .Distinct()
                .ToListAsync();

            var results = new List<EffectivePriceResult>();

            foreach (var skuId in skuIds)
            {
                var price = await GetEffectivePriceAsync(
                    tenantId, resellerId, skuId, countryCode, currencyCode);

                if (price is not null)
                    results.Add(price);
            }

            return results;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GetTenantPricingSummaryAsync
        // Calculates current monthly spend and potential saving after optimization.
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<TenantPricingSummary> GetTenantPricingSummaryAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "US",
            string currencyCode = "EUR")
        {
            // Load all active license assignments for this tenant
            var assignments = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId && a.AssignmentStatus == "Active")
                .ToListAsync();

            // Load all recommendations
            var recommendations = await _context.UserLicenseRecommendations
                .Where(r => r.TenantId == tenantId && r.Status == "Pending")
                .ToListAsync();

            // Get effective prices for all SKUs
            var effectivePrices = await GetEffectivePricesForTenantAsync(
                tenantId, resellerId, countryCode, currencyCode);

            var priceMap = effectivePrices.ToDictionary(p => p.SkuId, p => p);

            // Current spend — sum of effective price × users per SKU
            decimal currentMonthly = 0;
            var skuUserCounts = assignments
                .GroupBy(a => a.SkuId)
                .ToDictionary(g => g.Key, g => g.Count());

            foreach (KeyValuePair<string, int> kvp in skuUserCounts)
            {
                if (priceMap.TryGetValue(kvp.Key, out var price))
                    currentMonthly += price.EffectivePrice * kvp.Value;
            }

            // Recommended spend — apply recommendations
            decimal recommendedMonthly = currentMonthly;
            decimal totalSaving = 0;

            foreach (var rec in recommendations)
            {
                if (rec.RecommendationType == "Remove")
                {
                    // User should have license removed entirely
                    if (rec.CurrentSkuPartNumber is not null &&
                        priceMap.Values.FirstOrDefault(p =>
                            p.SkuPartNumber == rec.CurrentSkuPartNumber) is { } currentPrice)
                    {
                        totalSaving += currentPrice.EffectivePrice;
                        recommendedMonthly -= currentPrice.EffectivePrice;
                    }
                }
                else if (rec.RecommendationType == "Downgrade" &&
                         rec.RecommendedSkuPartNumber is not null)
                {
                    // Resolve recommended SKU price
                    var recPrice = await GetEffectivePriceAsync(
                        tenantId, resellerId,
                        priceMap.Values.FirstOrDefault(p =>
                            p.SkuPartNumber == rec.RecommendedSkuPartNumber)?.SkuId ?? "",
                        countryCode, currencyCode);

                    if (recPrice is not null && rec.CurrentMonthlyCost.HasValue)
                    {
                        var saving = rec.CurrentMonthlyCost.Value - recPrice.EffectivePrice;
                        totalSaving += saving;
                        recommendedMonthly -= saving;
                    }
                }
            }

            return new TenantPricingSummary
            {
                TenantId = tenantId,
                ResellerId = resellerId,
                CountryCode = countryCode,
                CurrencyCode = currencyCode,
                CurrentMonthlySpend = Math.Round(currentMonthly, 2),
                CurrentAnnualSpend = Math.Round(currentMonthly * 12, 2),
                RecommendedMonthly = Math.Round(recommendedMonthly, 2),
                RecommendedAnnual = Math.Round(recommendedMonthly * 12, 2),
                PotentialMonthlySaving = Math.Round(totalSaving, 2),
                PotentialAnnualSaving = Math.Round(totalSaving * 12, 2),
                SavingPercent = currentMonthly > 0
                                         ? Math.Round(totalSaving / currentMonthly * 100, 2)
                                         : 0,
                EffectivePrices = effectivePrices,
                ComputedAt = DateTimeOffset.UtcNow
            };
        }

        // ── Private helpers ───────────────────────────────────────────────────────

        /// <summary>
        /// Apply a fixed price or discount % to the result.
        /// FixedPrice takes precedence over DiscountPercent if both are set.
        /// </summary>
        private static void ApplyOverride(
            EffectivePriceResult result,
            decimal? fixedPrice,
            decimal? discountPercent,
            decimal listPrice)
        {
            if (fixedPrice.HasValue)
            {
                result.EffectivePrice = fixedPrice.Value;
                result.DiscountPercent = listPrice > 0
                    ? Math.Round((listPrice - fixedPrice.Value) / listPrice * 100, 2)
                    : null;
            }
            else if (discountPercent.HasValue)
            {
                result.DiscountPercent = discountPercent.Value;
                result.EffectivePrice = Math.Round(
                    listPrice * (1 - discountPercent.Value / 100), 6);
            }
        }
    }
}
