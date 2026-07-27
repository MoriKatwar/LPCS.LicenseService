namespace LPCS.LicenseService.DTOs
{
    public record UpdateBasePriceRequest(
        decimal? ErpCommercial = null,
        decimal? ErpCharity = null
    );
}
