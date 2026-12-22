using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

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
        //
        // Priority waterfall (highest → lowest):
        //   1. Tenant pricing override
        //   2. Reseller pricing override
        //   3. SuperAdmin pricing override
        //   4. PriceList import price (Partner Center)
        //   5. ERP fallback from license_component_map.erp_commercial
        //
        // Returns null only when no price can be determined AND no catalog entry
        // exists for the skuId.
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<EffectivePriceResult?> GetEffectivePriceAsync(
            Guid tenantId,
            Guid resellerId,
            string skuId,
            string countryCode = "NL",
            string currencyCode = "EUR")
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            // ── Step A: Resolve base price from price_list_items ──────────────────
            //
            // price_list_items.sku_id = Partner Center format  (cfq7ttc0lflx/0001)
            // license_component_map.sku_id = internal format   (M365_E3)
            // license_component_map.aliases_json contains the PC IDs.
            //
            // Try 1: direct sku_id match (handles price sheets imported with internal IDs)
            // Try 2: alias match via catalog entry's aliases_json

            PriceListItem? baseItem = await _context.PriceListItems
                .Include(i => i.PriceList)
                .Where(i =>
                    i.SkuId == skuId &&
                    i.CurrencyCode == currencyCode &&
                    i.PriceList.CountryCode == countryCode &&
                    i.PriceList.IsActive)
                .OrderByDescending(i => i.PriceList.EffectiveDate)
                .FirstOrDefaultAsync();

            // Try 2 — alias lookup if direct match failed
            if (baseItem is null)
            {
                var catalogEntry = await _context.LicenseComponentMaps
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.SkuId == skuId && c.IsActive);

                if (catalogEntry?.AliasesJson is not null)
                {
                    List<string> aliases;
                    try
                    {
                        aliases = System.Text.Json.JsonSerializer
                            .Deserialize<List<string>>(catalogEntry.AliasesJson)
                            ?? new();
                    }
                    catch { aliases = new(); }

                    if (aliases.Count > 0)
                    {
                        // Materialise aliases to a local list so EF can parameterise correctly.
                        // Contains() on a local List<string> translates to SQL IN (...).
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
            }

            // ── Step B: Build the base EffectivePriceResult ───────────────────────
            //
            // If still no price list item, fall back to catalog ERP price.
            // This must happen BEFORE we query overrides so that result is always
            // non-null when we reach the override steps.

            EffectivePriceResult result;

            if (baseItem is not null)
            {
                result = new EffectivePriceResult
                {
                    SkuId = baseItem.SkuId,
                    SkuPartNumber = baseItem.SkuPartNumber,
                    ProductName = baseItem.ProductName,
                    ListPrice = (decimal)baseItem.ErpPrice,//baseItem.ListPrice,
                    EffectivePrice = (decimal)baseItem.ErpPrice,
                    CurrencyCode = baseItem.CurrencyCode,
                    PricingLevel = PricingLevel.SuperAdmin,
                };
            }
            else
            {
                // ERP fallback — load catalog entry if not already loaded above
                var fallback = await _context.LicenseComponentMaps
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.SkuId == skuId && c.IsActive);

                if (fallback is null)
                {
                    _logger.LogWarning(
                        "No base price and no catalog entry for SKU {SkuId} " +
                        "({Country}/{Currency}). Skipping.",
                        skuId, countryCode, currencyCode);
                    return null;
                }

                var erpPrice = fallback.ErpCommercial;  // commercial is the safe default

                _logger.LogDebug(
                    "ERP fallback for SKU {SkuId} — {Price} EUR " +
                    "(no price_list_items row for {Country}/{Currency}).",
                    skuId, erpPrice, countryCode, currencyCode);

                result = new EffectivePriceResult
                {
                    SkuId = fallback.SkuId,
                    SkuPartNumber = fallback.SkuId,
                    ProductName = fallback.ProductName,
                    ListPrice = erpPrice,
                    EffectivePrice = erpPrice,
                    CurrencyCode = "EUR",
                    PricingLevel = PricingLevel.SuperAdmin,
                    PriceSourceLevel = "ErpFallback",
                };
            }

            // ── Step C: SuperAdmin platform override ──────────────────────────────
            //
            // FIX: baseItem may be null here (ERP fallback path), so we must NOT
            // dereference baseItem.CurrencyCode inside the EF LINQ expression.
            // Capture the currency string into a local variable first — EF will
            // then translate it as a constant parameter, not a deferred expression.

            var effectiveCurrency = result.CurrencyCode;   // ← always non-null at this point

            var superAdminOverride = await _context.SuperAdminPricingOverrides
                .FirstOrDefaultAsync(s =>
                    s.SkuId == skuId &&
                    s.IsActive == true &&
                    s.CurrencyCode == effectiveCurrency);

            // Currency-relaxed fallback: if no currency match, try any active row
            if (superAdminOverride is null)
            {
                superAdminOverride = await _context.SuperAdminPricingOverrides
                    .FirstOrDefaultAsync(s =>
                        s.SkuId == skuId &&
                        s.IsActive == true);
            }

            if (superAdminOverride is not null)
            {
                result.ListPrice = superAdminOverride.OverridePrice;
                result.EffectivePrice = superAdminOverride.OverridePrice;
                result.CurrencyCode = superAdminOverride.CurrencyCode;
                result.PricingLevel = PricingLevel.SuperAdmin;
                result.PriceSourceLevel = "SuperAdminOverride";

                _logger.LogDebug(
                    "SuperAdmin override — SKU {SkuId}, Price {Price} {Currency}",
                    skuId, superAdminOverride.OverridePrice, superAdminOverride.CurrencyCode);
            }

            // ── Step 1: Tenant override (highest priority) ────────────────────────

            var tenantOverride = await _context.TenantPricingOverrides
                .Where(t =>
                    t.TenantId == tenantId &&
                    t.SkuId == skuId &&
                    t.IsActive == true &&
                    (t.ValidFrom == null || t.ValidFrom <= today) &&
                    (t.ValidTo == null || t.ValidTo >= today))
                .FirstOrDefaultAsync();

            if (tenantOverride is not null)
            {
                ApplyOverride(result, tenantOverride.FixedPrice, tenantOverride.DiscountPercent, result.ListPrice);
                result.PricingLevel = PricingLevel.Tenant;

                _logger.LogDebug(
                    "Tenant override — SKU {SkuId}, Tenant {TenantId}, Price {Price}",
                    skuId, tenantId, result.EffectivePrice);

                return result;
            }

            // ── Step 2: Reseller override ─────────────────────────────────────────

            var resellerOverride = await _context.ResellerPricingOverrides
                .Where(r =>
                    r.ResellerId == resellerId &&
                    r.SkuId == skuId &&
                    r.IsActive == true &&
                    (r.ValidFrom == null || r.ValidFrom <= today) &&
                    (r.ValidTo == null || r.ValidTo >= today))
                .FirstOrDefaultAsync();

            if (resellerOverride is not null)
            {
                ApplyOverride(result, resellerOverride.FixedPrice, resellerOverride.DiscountPercent, result.ListPrice);
                result.PricingLevel = PricingLevel.Reseller;

                _logger.LogDebug(
                    "Reseller override — SKU {SkuId}, Reseller {ResellerId}, Price {Price}",
                    skuId, resellerId, result.EffectivePrice);

                return result;
            }

            // ── Step 3: Return base/SuperAdmin price ──────────────────────────────

            _logger.LogDebug(
                "Base price — SKU {SkuId}, ListPrice {Price} {Currency}",
                skuId, result.ListPrice, result.CurrencyCode);

            return result;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GetEffectivePricesForTenantAsync
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<List<EffectivePriceResult>> GetEffectivePricesForTenantAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "NL",
            string currencyCode = "EUR")
        {
            var skuIds = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId)
                .Select(a => a.SkuId)
                .Distinct()
                .ToListAsync();

            var results = new List<EffectivePriceResult>(skuIds.Count);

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
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<TenantPricingSummary> GetTenantPricingSummaryAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "NL",
            string currencyCode = "EUR")
        {
            var assignments = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId && (a.AssignmentStatus == "Active" || a.AssignmentStatus == "Warning"))
                .ToListAsync();

            var recommendations = await _context.UserLicenseRecommendations
                .Where(r => r.TenantId == tenantId && r.Status == "Pending")
                .ToListAsync();

            var effectivePrices = await GetEffectivePricesForTenantAsync(
                tenantId, resellerId, countryCode, currencyCode);

            var priceBySkuId = effectivePrices.ToDictionary(p => p.SkuId, StringComparer.OrdinalIgnoreCase);
            var priceBySkuPn = effectivePrices
                .Where(p => !string.IsNullOrWhiteSpace(p.SkuPartNumber))
                .GroupBy(p => p.SkuPartNumber!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Current spend
            decimal currentMonthly = assignments
                .GroupBy(a => a.SkuId, StringComparer.OrdinalIgnoreCase)
                .Sum(g => priceBySkuId.TryGetValue(g.Key, out var p) ? p.EffectivePrice * g.Count() : 0m);

            // Recommended spend
            decimal totalSaving = 0m;
            decimal recommendedMonthly = currentMonthly;

            foreach (var rec in recommendations)
            {
                if (rec.RecommendationType == "Remove")
                {
                    var currentSkuPn = rec.CurrentSkuPartNumber;
                    if (currentSkuPn is not null &&
                        priceBySkuPn.TryGetValue(currentSkuPn, out var cp))
                    {
                        totalSaving += cp.EffectivePrice;
                        recommendedMonthly -= cp.EffectivePrice;
                    }
                }
                else if (rec.RecommendationType == "Downgrade" &&
                         rec.RecommendedSkuPartNumber is not null)
                {
                    // Resolve recommended SKU price by SkuPartNumber → SkuId
                    string? recommendedSkuId = priceBySkuPn.TryGetValue(
                        rec.RecommendedSkuPartNumber, out var rp) ? rp.SkuId : null;

                    if (recommendedSkuId is not null)
                    {
                        var recPrice = await GetEffectivePriceAsync(
                            tenantId, resellerId, recommendedSkuId, countryCode, currencyCode);

                        if (recPrice is not null && rec.CurrentMonthlyCost.HasValue)
                        {
                            var saving = rec.CurrentMonthlyCost.Value - recPrice.EffectivePrice;
                            totalSaving += saving;
                            recommendedMonthly -= saving;
                        }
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
                    : 0m,
                EffectivePrices = effectivePrices,
                ComputedAt = DateTimeOffset.UtcNow,
            };
        }

        // ── Private helpers ───────────────────────────────────────────────────────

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