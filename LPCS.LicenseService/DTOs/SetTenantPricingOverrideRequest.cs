namespace LPCS.LicenseService.DTOs
{
    /// <summary>
    /// Provide exactly one of: DiscountPercent, FixedPrice, or BasePrice.
    /// BasePrice is accepted as a plain-value alias for FixedPrice.
    /// </summary>
    public record SetTenantPricingOverrideRequest(
        Guid TenantId,
        Guid ResellerId,
        string SkuId,
        string? SkuPartNumber,
        decimal? DiscountPercent,
        decimal? FixedPrice,
        /// <summary>Alias for FixedPrice — set the override to this exact EUR/month price.</summary>
        decimal? BasePrice,
        string? CurrencyCode,
        string? Notes,
        DateOnly? ValidFrom,
        DateOnly? ValidTo,
        decimal? erpPrice
    );
}   
