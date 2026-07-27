namespace LPCS.LicenseService.DTOs
{
    public record TenantSavingsRow(
        Guid TenantId,
        string TenantName,
        decimal CurrentSpend,
        decimal OptimisedSpend,
        decimal MonthlySavings,
        decimal AnnualSavings,
        decimal SavingPercent,
        int UsersAnalyzed,
        int UsersWithSavings,
        DateTimeOffset LastRunAt
    );
}
