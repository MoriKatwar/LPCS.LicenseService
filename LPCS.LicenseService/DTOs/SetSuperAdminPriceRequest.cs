namespace LPCS.LicenseService.DTOs
{
    public record SetSuperAdminPriceRequest(
        decimal OverridePrice,
        string? CurrencyCode = "EUR",
        string? Notes = null,
        string? SkuPartNumber = null
    );
}
