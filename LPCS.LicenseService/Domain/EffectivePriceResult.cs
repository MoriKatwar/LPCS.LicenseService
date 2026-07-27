namespace LPCS.LicenseService.Domain
{
    // ── EFFECTIVE PRICE RESULT ────────────────────────────────────────────────────
    // Returned by PricingService.GetEffectivePriceAsync() — not a DB table.
    // Represents the resolved price for one SKU for a given tenant.
    // ══════════════════════════════════════════════════════════════════════════════
    public class EffectivePriceResult
    {
        public string SkuId { get; set; } = null!;
        public string SkuPartNumber { get; set; } = null!;
        public string? ProductName { get; set; }
        public decimal ListPrice { get; set; }    // Super Admin base
        public decimal EffectivePrice { get; set; }    // final resolved price
        public decimal? DiscountPercent { get; set; }    // discount applied (if any)
        public string CurrencyCode { get; set; } = null!;

        /// <summary>Which level resolved this price.</summary>
        public PricingLevel PricingLevel { get; set; }

        public decimal MonthlyCostPerUser => EffectivePrice;
        public decimal AnnualCostPerUser => EffectivePrice * 12;
        public string PriceSourceLevel { get; set; }
}

    public enum PricingLevel
    {
        SuperAdmin,   // fallback — Partner Center list_price
        Reseller,     // reseller override applied
        Tenant        // tenant override applied (highest priority)
    }
}
