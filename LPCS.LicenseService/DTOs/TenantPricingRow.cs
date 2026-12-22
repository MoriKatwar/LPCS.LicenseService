namespace LPCS.LicenseService.DTOs
{
    public record TenantPricingResponse(
        List<string> AvailableSegments,
        List<TenantPricingRow> Items
    );
    public record TenantPricingRow(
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
