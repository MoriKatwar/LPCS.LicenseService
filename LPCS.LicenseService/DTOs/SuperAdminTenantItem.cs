namespace LPCS.LicenseService.DTOs
{
    public record SuperAdminTenantItem(
        Guid TenantId,
        string TenantName,
        string? ResellerName,
        int TotalUsers,
        int LicensesCount,
        decimal MonthlySpend,
        decimal SavingsPotential,
        decimal SavingPercent,
        DateTimeOffset LastOptimisedAt
    );
}
