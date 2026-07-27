namespace LPCS.LicenseService.DTOs
{
    public record LicenseMappingRules(
        string MinimumTier,
        List<string> IncludedSkuIds,
        List<string> AliasSkuIds
    );
}
