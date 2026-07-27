namespace LPCS.LicenseService.DTOs
{
    public record UpdateLicenseRequest(
        string? ProductName = null,
        decimal? ErpCommercial = null,
        decimal? ErpCharity = null,
        int? SortOrder = null,
        bool? IsActive = null
    );
}
