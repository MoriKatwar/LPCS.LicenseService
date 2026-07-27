namespace LPCS.LicenseService.DTOs
{
    /// <summary>
    /// Summary section shown at the top of the optimization page.
    /// Total Current Cost | Total Optimised Cost | Total Savings
    /// </summary>
    public record OptimizationSummary(
        decimal TotalCurrentCost,
        decimal TotalOptimisedCost,
        decimal TotalSavings,
        decimal SavingPercent,
        int TotalUsers,
        int UsersWithSavings,
        int PendingApprovals,
        int ApprovedCount,
        int DismissedCount
    );
}
