namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESPONSE MODELS — User Optimisation Report
    // ══════════════════════════════════════════════════════════════════════════════

    public record UserOptimizationReport(
        Guid TenantId,
        DateTimeOffset ReportGeneratedAt,
        OptimizationReportSummary Summary,
        List<UserOptimizationRow> Rows,
        int Total, int Page, int Limit, int Pages
    );

    public record OptimizationReportSummary(
        int TotalUsers,
        int UsersWithSavings,
        int DowngradeCount,
        int RemoveCount,
        int InactiveCount,
        int AlreadyOptimalCount,
        int NoChangeCount,
        int PendingCount,
        int ApprovedCount,
        int AppliedCount,
        int DismissedCount,
        decimal TotalCurrentCost,
        decimal TotalOptimisedCost,
        decimal TotalMonthlySaving,
        decimal TotalAnnualSaving
    );

    public record UserOptimizationRow(
        // Identity
        Guid TenantUserId,
        string DisplayName,
        string? UserPrincipalName,

        // Activity
        string? ActivityStatus,
        int? DaysSinceLastActivity,
        string? OfficePlatform,
        string? TeamsPlatform,

        // Product usage flags
        bool UsesExchange, bool UsesTeams, bool UsesOneDrive,
        bool UsesSharePoint, bool UsesLocalOffice,

        // Mailbox
        decimal? MailboxSizeGb,
        string? RequiredExchangePlan,

        // Feature requirements
        string? MinimumTier,
        bool NeedsEmailPlan1, bool NeedsEmailPlan2,
        bool NeedsOfficeApps, bool NeedsAdvancedSec, bool NeedsAdvancedComp,

        // Current licence
        string? CurrentSkuId,
        string CurrentLicense,
        decimal CurrentMonthlyCost,
        decimal CurrentAnnualCost,

        // Recommendation
        string RecommendationType,
        string? RecommendedSkuId,
        string RecommendedLicense,
        decimal RecommendedMonthlyCost,

        // Savings
        decimal MonthlySaving,
        decimal AnnualSaving,
        decimal SavingPercent,

        // Workflow
        string Status,
        string? Reason,
        DateTimeOffset? ApprovedAt,
        DateTimeOffset? AppliedAt,
        DateTimeOffset? DismissedAt,
        DateTimeOffset ComputedAt
    );

}
