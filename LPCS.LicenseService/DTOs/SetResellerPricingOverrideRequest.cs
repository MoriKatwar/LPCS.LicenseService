namespace LPCS.LicenseService.DTOs
{
    /// <summary>
    /// Set a reseller pricing override for a SKU.
    /// Provide exactly one of: DiscountPercent, FixedPrice, or BasePrice.
    /// BasePrice is accepted as a plain-value alias for FixedPrice (set the override to that exact price).
    /// </summary>
    public record SetResellerPricingOverrideRequest(
        Guid ResellerId,
        string SkuId,
        string? SkuPartNumber,
        decimal? DiscountPercent,
        decimal? finalPrice,
        /// <summary>Alias for FixedPrice — set the override to this exact EUR/month price.</summary>
        decimal? BasePrice,
        string? CurrencyCode,
        string? Notes,
        DateOnly? ValidFrom,
        DateOnly? ValidTo,
        decimal? erpPrice
    );
}
