namespace LPCS.LicenseService.DTOs
{
    public record MonthlySpendRow(
        string Period,          // e.g. "2026-03"
        decimal TotalSpend,
        decimal TotalSavings,
        int TenantCount
    );
}
