namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESPONSE MODELS — Monthly Savings Report
    // ══════════════════════════════════════════════════════════════════════════════

    public record MonthlySavingsReport(
        Guid TenantId,
        string CurrencyCode,
        DateTimeOffset ReportGeneratedAt,
        DateTimeOffset LastOptimisationRun,

        // Headline KPIs
        decimal CurrentMonthlySpend,
        decimal CurrentAnnualSpend,
        decimal OptimisedMonthlySpend,
        decimal OptimisedAnnualSpend,
        decimal PotentialMonthlySaving,
        decimal PotentialAnnualSaving,
        decimal SavingPercent,

        // Context
        int TotalUsersAnalyzed,
        int UsersWithSavings,
        int InactiveUsers,
        int DowngradeCandidates,
        int AlreadyOptimal,

        // Detail
        SavingBreakdownDetail BreakdownByType,
        WorkflowStatusCounts WorkflowStatus,
        ActivityBreakdown ActivityBreakdown,
        List<SavingsOpportunityRow> TopOpportunities
    );

    public record SavingBreakdownDetail(
        decimal Downgrade, int DowngradeCount,
        decimal Remove, int RemoveCount,
        decimal InactiveUser, int InactiveUserCount,
        decimal TotalMonthly,
        decimal TotalAnnual
    );

    public record WorkflowStatusCounts(
        int Pending, int Approved, int Applied, int Dismissed,
        int AlreadyOptimal, int NoChange
    );

    public record ActivityBreakdown(
        int Active,    // Active + New
        int Idle,
        int LongIdle,
        int Inactive,  // Inactive + Blocked
        int Total
    );

    public record SavingsOpportunityRow(
        Guid TenantUserId,
        string DisplayName,
        string? UserPrincipalName,
        string CurrentLicense,
        string RecommendedLicense,
        decimal CurrentMonthlyCost,
        decimal RecommendedMonthlyCost,
        decimal MonthlySaving,
        decimal AnnualSaving,
        decimal SavingPercent,
        string RecommendationType,
        string Status,
        string? Reason
    );

}
