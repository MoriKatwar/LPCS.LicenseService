namespace LPCS.LicenseService.DTOs
{
    public record PartnerLoginUrlResponse(
        string LoginUrl,
        int ExpiresInSeconds,
        string Instructions
    );
}
