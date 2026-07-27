namespace LPCS.LicenseService.DTOs
{
    public record OptimizationSummaryResponse(
        Guid TenantId,

        // ── Summary section (monthly) ─────────────────────────────────────────
        decimal TotalCurrentCost,    // what the tenant pays now  e.g. 18000.00
        decimal TotalOptimisedCost,  // projected after recommendations applied e.g. 14500.00
        decimal TotalSavings,        // TotalCurrentCost - TotalOptimisedCost   e.g. 3500.00

        // ── Annual projections ────────────────────────────────────────────────
        decimal TotalCurrentCostAnnual,
        decimal TotalOptimisedCostAnnual,
        decimal TotalSavingsAnnual,

        // ── Context ───────────────────────────────────────────────────────────
        decimal SavingPercent,         // e.g. 19.4
        int TotalUsersAnalyzed,
        int UsersWithSavings,
        int InactiveUsers,
        int DowngradeCandidates,
        DateTimeOffset ComputedAt      // when the engine last ran
    );
}
