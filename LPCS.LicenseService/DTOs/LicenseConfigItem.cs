namespace LPCS.LicenseService.DTOs
{
    public record LicenseConfigItem(
        string SkuId,
        string LicenseName,
        string SkuType,
        string Tier,
        string UserType,
        int? MaxQty,
        bool Purchasable,
        LicenseFeatures Features,
        LicenseMappingRules MappingRules,
        decimal ErpCommercial,
        decimal? ErpCharity,
        int SortOrder
    );
}
