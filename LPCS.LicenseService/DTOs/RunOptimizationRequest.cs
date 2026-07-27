namespace LPCS.LicenseService.DTOs
{
    public record RunOptimizationRequest(
        Guid TenantId,
        Guid ResellerId,
        string? CountryCode,
        string? CurrencyCode
    );
}
