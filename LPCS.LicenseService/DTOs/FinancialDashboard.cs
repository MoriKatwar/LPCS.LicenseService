namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESPONSE MODELS — Financial Dashboard
    // ══════════════════════════════════════════════════════════════════════════════

    public record FinancialDashboard(
        Guid TenantId,
        string CurrencyCode,

        // ── Headline KPI cards (front-end summary tiles) ──────────────────────────
        decimal TotalSpend,            // Total Spend    e.g. 18000.00
        decimal Optimized,             // Optimized      e.g. 14500.00
        decimal Savings,               // Savings        e.g.  3500.00

        // ── Monthly detail ────────────────────────────────────────────────────────
        decimal CurrentMonthlySpend,
        decimal CurrentAnnualSpend,
        decimal OptimisedMonthlySpend,
        decimal OptimisedAnnualSpend,
        decimal PotentialMonthlySaving,
        decimal PotentialAnnualSaving,
        decimal SavingPercent,

        // ── Breakdown by recommendation type ─────────────────────────────────────
        SavingBreakdown BreakdownByType,

        // ── Workflow counts ───────────────────────────────────────────────────────
        RecommendationCounts RecommendationCounts,

        // ── Top 10 users by savings potential ─────────────────────────────────────
        List<TopSaverItem> TopSavers,

        // ── Meta ──────────────────────────────────────────────────────────────────
        DateTimeOffset? LastComputedAt
    );

    public record SavingBreakdown(
        decimal DowngradeSaving,   // savings from downgrading to cheaper SKU
        decimal RemoveSaving,      // savings from removing inactive user licences
        decimal InactiveSaving     // savings from flagged inactive users
    );

    public record RecommendationCounts(
        int Pending,
        int Approved,
        int Applied,
        int Dismissed
    );

    public record TopSaverItem(
        Guid UserId,
        string DisplayName,           // Full name — e.g. "John Smith"
        string? UserPrincipalName,     // UPN / email
        string? CurrentProduct,
        string? RecommendedProduct,
        decimal CurrentMonthlyCost,
        decimal RecommendedMonthlyCost,
        decimal MonthlySaving,
        decimal AnnualSaving,
        string RecommendationType
    );

}
