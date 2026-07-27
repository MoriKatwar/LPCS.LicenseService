namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // TENANT DASHBOARD DTOs
    // ══════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Complete tenant dashboard — KPI cards + 5 chart data structures.
    /// Single call powers the entire dashboard screen.
    /// </summary>
    public record TenantDashboard(
        TenantKPIs KPIs,

        // Charts — null when data hasn't been synced/computed yet
        ChartData? ActivityDistribution,  // pie/donut  — Active / Idle / Inactive
        ChartData? LicenceUsage,          // grouped bar — purchased vs assigned per SKU
        ChartData? SavingsGraph,          // horizontal bar — top-10 users current vs optimised
        ChartData? ProductUsage,          // horizontal bar — Exchange/Teams/OneDrive/SharePoint
        ChartData SpendComparison        // 3-bar headline — Current / Optimised / Savings
    );

    /// <summary>
    /// KPI card values — displayed as summary tiles at the top of the dashboard.
    /// </summary>
    public record TenantKPIs(
        // User counts
        // ActiveUsers  = Active + New (newly onboarded)
        // InactiveUsers = Inactive + Blocked
        int TotalUsers,
        int ActiveUsers,           // Active + New
        int IdleUsers,             // last sign-in 30–90 days ago
        int LongIdleUsers,         // last sign-in 90–180 days ago (treated as inactive by engine)
        int InactiveUsers,         // Inactive (>180 days) + Blocked

        // Licence
        int AssignedLicences,      // distinct users with ≥1 licence

        // Spend (monthly, in CurrencyCode)
        decimal CurrentSpend,          // total monthly spend at current prices
        decimal OptimisedSpend,        // projected spend after all recommendations applied
        decimal SavingsPotential,      // CurrentSpend − OptimisedSpend
        decimal SavingPercent,         // SavingsPotential / CurrentSpend × 100

        // Status
        int PendingRecommendations,
        string CurrencyCode,
        DateTimeOffset? LastSyncedAt,
        DateTimeOffset? OptimisationRunAt
    );

    /// <summary>
    /// Generic chart data structure — maps directly to Chart.js / Recharts / ApexCharts.
    /// Labels  → X-axis labels or pie segment names.
    /// Series  → one ChartSeries per dataset (bar group, line, pie set).
    /// Annotations → human-readable label per data point (shown as tooltips or text).
    /// </summary>
    public record ChartData(
        string Title,
        List<string> Labels,
        List<ChartSeries> Series,
        List<string>? Annotations = null
    );

    /// <summary>One dataset within a chart (e.g. one bar colour, one line).</summary>
    public record ChartSeries(
        string Name,    // e.g. "Current Cost", "Assigned"
        List<decimal> Data     // one value per Label
    );
}
