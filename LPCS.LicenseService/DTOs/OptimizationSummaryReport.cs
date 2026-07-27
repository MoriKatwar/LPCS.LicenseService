namespace LPCS.LicenseService.DTOs
{
    public record OptimizationSummaryReport(
        int TotalTenantsAnalyzed,
        int TotalUsersAnalyzed,
        int TotalUsersWithSavings,
        int TotalInactiveUsers,
        decimal TotalCurrentSpend,
        decimal TotalOptimisedSpend,
        decimal TotalMonthlySavings,
        decimal TotalAnnualSavings,
        decimal SavingPercent,
        int PendingRecommendations,
        int ApprovedRecommendations,
        int AppliedRecommendations,
        int DismissedRecommendations,
        string CurrencyCode
    );
}
