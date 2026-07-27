namespace LPCS.LicenseService.DTOs
{
    public record CatalogSeedResponse(
        bool AlreadySeeded,
        int SkuCount,
        string Message
    );
}
