namespace LPCS.LicenseService.DTOs
{
    public record ResellerReports(
        Guid ResellerId,
        string CurrencyCode,
        List<TenantSavingsRow> TenantSavings,
        List<MonthlySpendRow> MonthlySpend,
        OptimizationSummaryReport OptimizationSummary
    );
}
