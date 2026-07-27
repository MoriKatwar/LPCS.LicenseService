namespace LPCS.LicenseService.DTOs
{
    public record LicenseFeatures(
        bool Exchange,
        bool Teams,
        bool OneDrive,
        bool SharePoint,
        bool OfficeApps,
        bool AdvancedSecurity,
        bool AdvancedCompliance
    );
}
