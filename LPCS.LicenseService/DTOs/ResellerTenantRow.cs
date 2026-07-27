namespace LPCS.LicenseService.DTOs
{
    public record ResellerTenantRow(
        Guid TenantId,
        string TenantName,
        int UsersCount,
        int LicensesAssigned,
        decimal MonthlySpend,
        decimal MonthlySavings,
        decimal SavingPercent,
        DateTimeOffset LastOptimisedAt
    );
}
