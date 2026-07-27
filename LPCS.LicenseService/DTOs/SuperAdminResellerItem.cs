namespace LPCS.LicenseService.DTOs
{
    public record SuperAdminResellerItem(
        Guid ResellerId,
        string ResellerName,
        string? CompanyName,
        int TotalTenants,
        int TotalUsers,
        decimal MonthlySpend,
        decimal SavingsPotential,
        bool IsActive
    );
}
