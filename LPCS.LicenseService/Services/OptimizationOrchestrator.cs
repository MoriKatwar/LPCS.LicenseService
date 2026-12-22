using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Interfaces;

namespace LPCS.LicenseService.Services
{
    public class OptimizationOrchestrator : IOptimizationOrchestrator
    {
        private readonly IActivityClassifier _step1;
        private readonly IFeatureMapper _step2;
        private readonly IOptimizationEngine _steps345;
        private readonly ILogger<OptimizationOrchestrator> _logger;

        public OptimizationOrchestrator(
            IActivityClassifier step1,
            IFeatureMapper step2,
            IOptimizationEngine steps345,
            ILogger<OptimizationOrchestrator> logger)
        {
            _step1 = step1;
            _step2 = step2;
            _steps345 = steps345;
            _logger = logger;
        }

        public async Task<OptimizationRunResult> RunAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "EU",
            string currencyCode = "EUR")
        {
            _logger.LogInformation(
                "OptimizationOrchestrator — starting full run for tenant {TenantId}", tenantId);

            var sw = System.Diagnostics.Stopwatch.StartNew();

            // ── Step 1: Classify activity ─────────────────────────────────────────
            var step1Count = await _step1.ClassifyTenantAsync(tenantId, resellerId);

            // ── Step 2: Map feature requirements ─────────────────────────────────
            var step2Count = await _step2.MapTenantFeaturesAsync(tenantId, resellerId);

            // ── Steps 3-5: Map components → recommend → calculate savings ─────────
            var summary = await _steps345.RunForTenantAsync(
                tenantId, resellerId, countryCode, currencyCode);

            sw.Stop();

            _logger.LogInformation(
                "OptimizationOrchestrator complete — tenant {TenantId}, " +
                "{Users} users, {Saving:F2} {Currency}/month potential saving, " +
                "elapsed: {Ms}ms",
                tenantId, step1Count, summary.TotalMonthlySaving, currencyCode, sw.ElapsedMilliseconds);

            return new OptimizationRunResult
            {
                TenantId = tenantId,
                TotalUsersAnalyzed = step1Count,
                UsersWithSavings = summary.UsersWithSavings,
                InactiveUsers = summary.InactiveUsers,
                DowngradeCandidates = summary.DowngradeCandidates,
                AlreadyOptimal = summary.AlreadyOptimal,
                TotalMonthlySaving = summary.TotalMonthlySaving,
                TotalAnnualSaving = summary.TotalAnnualSaving,
                CurrentMonthlySpend = summary.CurrentMonthlySpend,
                SavingPercent = summary.SavingPercent,
                CurrencyCode = currencyCode,
                ComputedAt = summary.ComputedAt,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
    }
}
