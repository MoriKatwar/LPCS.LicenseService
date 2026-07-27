using LPCS.LicenseService.DTOs;

namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // OPTIMIZATION ORCHESTRATOR
    //
    // Runs all 5 steps for a tenant in the correct order:
    //   1. ActivityClassifier   → user_activity_profiles
    //   2. FeatureMapper        → user_feature_requirements
    //   3-5. OptimizationEngine → user_license_recommendations
    //                           + tenant_optimization_summaries
    //
    // Called by:
    //   - POST /api/optimization/run  (manual trigger)
    //   - ScheduledOptimizationJob    (monthly background job)
    // ══════════════════════════════════════════════════════════════════════════════

    public interface IOptimizationOrchestrator
    {
        Task<OptimizationRunResult> RunAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "EU",
            string currencyCode = "EUR");
    }
}
