namespace LPCS.LicenseService.DTOs
{
    public record SuperAdminPricingItem(
        string SkuId,
        string SkuPartNumber,
        string LicenseName,
        string Tier,
        string SkuType,
        string UserType,

        // Price layers — all visible to super admin
        decimal? ImportedListPrice,      // raw Partner Center import — read-only
        SuperAdminOverrideDetail? SuperAdminOverride,  // SA platform override — never overwritten by import
        decimal EffectiveBasePrice,     // SA override ?? PriceList ?? CatalogERP

        decimal? PartnerPrice,           // what the CSP pays Microsoft (from PC import)
        decimal CatalogErpEur,          // license_component_map.erp_commercial — always available
        decimal? CatalogCharityEur,      // license_component_map.erp_charity
        string CurrencyCode,
        string PriceSourceLevel,       // SuperAdminOverride | PartnerCenterImport | CatalogERP

        List<PricingOverrideItem> ResellerOverrides
    );

    public record SuperAdminOverrideDetail(
        Guid Id,
        decimal OverridePrice,
        string CurrencyCode,
        string? Notes,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt
    );

    public record SuperAdminPricingRow(
       string SkuId,
       string ProductName,
       string SkuPartNumber,
       decimal? PartnerPrice,         // Partner Center / catalog list price
       decimal? ErpPrice,
       string Segment,
       string CurrencyCode
   );
}
