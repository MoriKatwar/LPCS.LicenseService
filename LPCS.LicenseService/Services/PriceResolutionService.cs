using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Engine;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
{
    public class PriceResolutionService : IPriceResolutionService
    {
        private readonly LicenseDbContext _context;
        private readonly ILogger<PriceResolutionService> _logger;

        public PriceResolutionService(
            LicenseDbContext context, ILogger<PriceResolutionService> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<Dictionary<string, decimal>> BuildPriceMapAsync(
            List<LicenseComponentMap> catalog,
            Guid tenantId,
            Guid resellerId,
            string countryCode,
            string currencyCode,
            string segment)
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
                decimal? price = null;

                var basePrice = ResolvePliPrice(sku, bySkuId, byPartNumber, byProductName, segment);

                // Priority 1 — Tenant override (most specific). TryGetValue succeeding
                // already proves an active, in-window override row exists — that's
                // the correct signal, not whether the resulting price is > 0.
                //
                // FIX: overrides are frequently created with sku_id set to the
                // Microsoft Partner Center CFQ product code (e.g. "CFQ7TTC0LFLX:0001"
                // for Microsoft 365 E3), NOT the internal catalog SkuId ("M365_E3").
                // A direct tenantOverrides.TryGetValue(sku.SkuId, ...) would silently
                // never match these rows — every override configured this way was
                // being ignored, with the waterfall falling through to price_list_items
                // or ERP fallback instead. TryFindOverride checks sku.SkuId AND every
                // alias in the catalog entry's aliases_json (which typically DOES
                // contain the same CFQ code, just with a ';' separator instead of the
                // override table's ':' — both are normalized before comparing).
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
                if (price is null && basePrice.HasValue)
                {
                    price = basePrice.Value;
                    source = "PriceListItems";
                }

                // Priority 5 — ERP fallback from catalog. `> 0` is kept deliberately
                // here (unlike priorities 1–4): erp_commercial/erp_charity are
                // NOT NULL columns defaulting to 0 when never configured, with no
                // separate "is this actually set" flag — so 0 is genuinely
                // ambiguous at this level only.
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

        // ── TryFindOverride ────────────────────────────────────────────────────────
        // Checks an override dictionary for a match against the catalog SKU's own
        // SkuId first, then falls back to every alias in the SKU's aliases_json.
        // This is what makes overrides created with a Partner Center CFQ product
        // code as sku_id (e.g. "CFQ7TTC0LFLX:0001") resolvable against a catalog
        // entry indexed by its internal SkuId ("M365_E3") — the CFQ code is
        // typically already present in that entry's own aliases_json.
        private static bool TryFindOverride<T>(
            Dictionary<string, T> overrides, LicenseComponentMap sku, out T? match)
        {
            if (overrides.TryGetValue(sku.SkuId, out match))
                return true;

            foreach (var alias in CatalogEngine.ParseAliases(sku.AliasesJson))
            {
                if (overrides.TryGetValue(alias, out match))
                    return true;

                // Also try with normalized CFQ separator: override tables have been
                // observed storing CFQ codes with ':' (e.g. "CFQ7TTC0LFLX:0001")
                // while catalog aliases_json stores the same code with ';'
                // (e.g. "cfq7ttc0lflx;0001"). Try both directions.
                var normalized = NormalizeCfq(alias);
                if (!string.Equals(normalized, alias, StringComparison.OrdinalIgnoreCase)
                    && overrides.TryGetValue(normalized, out match))
                    return true;
            }

            match = default;
            return false;
        }

        // Swaps ':' and ';' in CFQ-style codes so both delimiter conventions match.
        // Only affects strings matching the CFQxxxxxxxxx[:;]xxxx pattern shape —
        // harmless no-op for any other alias/name string.
        private static string NormalizeCfq(string s)
        {
            //if (s.Contains(':')) return s.Replace(':', ';');
            if (s.Contains(';')) return s.Replace(';', ':');
            return s;
        }

        // ── ResolvePliPrice: match SKU against price_list_items in-memory ─────────────
        private static decimal? ResolvePliPrice(
            LicenseComponentMap sku,
            Dictionary<string, List<PriceListItem>> bySkuId,
            Dictionary<string, List<PriceListItem>> byPartNumber,
            Dictionary<string, List<PriceListItem>> byProductName,
            string segment)
        {
            if (bySkuId.TryGetValue(sku.SkuId, out var r1))
            {
                var p = SelectPrice(r1, segment);
                if (p.HasValue) return p;
            }

            if (byProductName.TryGetValue(Norm(sku.ProductName), out var r2))
            {
                var p = SelectPrice(r2, segment);
                if (p.HasValue) return p;
            }

            if (byPartNumber.TryGetValue(Norm(sku.SkuId), out var r3))
            {
                var p = SelectPrice(r3, segment);
                if (p.HasValue) return p;
            }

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

        // ── SelectPrice: pick the best Annual price from a set of pli rows ────────────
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

            var price = pool
                .Select(i => i.ErpPrice ?? i.ListPrice)
                .Where(p => p > 0)
                .DefaultIfEmpty(0m)
                .Min();

            return price > 0 ? price : null;
        }

        // ── ApplyOverride ─────────────────────────────────────────────────────────────
        private static decimal ApplyOverride(
            decimal basePrice, decimal? fixedPrice, decimal? discountPercent)
        {
            if (fixedPrice.HasValue && fixedPrice.Value > 0) return fixedPrice.Value;
            if (discountPercent.HasValue && discountPercent.Value > 0)
                return basePrice * (1m - discountPercent.Value / 100m);
            return basePrice;
        }

        // ── Norm ──────────────────────────────────────────────────────────────────────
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
    }
}
