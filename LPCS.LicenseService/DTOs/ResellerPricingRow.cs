namespace LPCS.LicenseService.DTOs
{
    /*
    // ── Pricing Overrides ─────────────────────────────────────────────────────────
    public record ResellerPricingRow(
        Guid? OverrideId,        // null = no override set, showing base price
        string SkuId,
        string SkuPartNumber,
        string LicenseName,       // human-readable product name
        decimal BasePrice,         // Partner Center / catalog list price
        decimal? DiscountPercent,   // e.g. 10.00 = 10% off base price
        decimal? FixedPrice,        // overrides base entirely when set
        decimal FinalPrice,        // effective price (base when no override)
        string CurrencyCode,
        string? Notes,
        DateOnly? ValidFrom,
        DateOnly? ValidTo
    );
    */
    // ── Pricing Overrides ─────────────────────────────────────────────────────────
    public record ResellerPricingRow(
        Guid? OverrideId,        // null = no override set, showing base price
        string SkuId,
        string ProductName,
        string SkuPartNumber,
        decimal? PartnerPrice,         // Partner Center / catalog list price
        decimal? ErpPrice, 
        string Segment,
        string CurrencyCode,
        string? Notes,
        DateOnly? ValidFrom,
        DateOnly? ValidTo,
        bool? IsOverride
    );
}
