using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Jobs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // OPTIMIZATION SCHEDULED JOB
    //
    // Re-runs the optimization engine for every active tenant on a recurring
    // interval (default: every 1 hour, configurable via appsettings).
    //
    // WHY THIS EXISTS:
    // UserLicenseRecommendation rows are a point-in-time snapshot — they only
    // update when OptimizationOrchestrator.RunAsync() executes for a tenant.
    // Pricing overrides (Tenant/Reseller/SuperAdmin) can change at any time via
    // the Pricing Controller, but nothing automatically re-triggers optimization
    // when that happens. This job closes that gap by periodically re-running
    // optimization for all tenants, so recommendations reflect current pricing
    // within one interval instead of staying stale until someone manually
    // triggers a run.
    //
    // Mirrors the resilience pattern used by ScheduledSyncJob (ImportService):
    //   - waits for DI container startup
    //   - checks how long ago the last run actually happened before running
    //     again, so a service restart doesn't cause back-to-back runs
    //   - per-tenant try/catch so one tenant's failure doesn't abort the batch
    // ══════════════════════════════════════════════════════════════════════════════
    public class OptimizationScheduledJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<OptimizationScheduledJob> _logger;
        private readonly IConfiguration _config;

        public OptimizationScheduledJob(
            IServiceScopeFactory scopeFactory,
            ILogger<OptimizationScheduledJob> logger,
            IConfiguration config)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _config = config;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var intervalHours = _config.GetValue<double>("OptimizationJob:IntervalHours", 1.0);
            var interval = TimeSpan.FromHours(intervalHours);

            _logger.LogInformation(
                "OptimizationScheduledJob started — interval: {Hours}h", intervalHours);

            // Let the DI container and DB connections finish initialising.
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var waitTime = await GetTimeUntilNextRunAsync(interval, stoppingToken);

                if (waitTime > TimeSpan.Zero)
                {
                    _logger.LogInformation(
                        "OptimizationScheduledJob — next run in {Minutes:F0} min", waitTime.TotalMinutes);
                    try { await Task.Delay(waitTime, stoppingToken); }
                    catch (TaskCanceledException) { break; }
                }

                if (stoppingToken.IsCancellationRequested) break;

                await RunForAllTenantsAsync(stoppingToken);

                // Sleep the full interval before checking again — avoids a tight
                // loop if RunForAllTenantsAsync returns quickly (e.g. no tenants).
                try { await Task.Delay(interval, stoppingToken); }
                catch (TaskCanceledException) { break; }
            }

            _logger.LogInformation("OptimizationScheduledJob stopping.");
        }

        private async Task RunForAllTenantsAsync(CancellationToken stoppingToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<LicenseDbContext>();

            // ── Build the tenant list ────────────────────────────────────────
            // IMPORTANT: LicenseDbContext has no canonical Tenant table (Tenant
            // master data + its owning ResellerId live in a different service's
            // database — AuthService). There is no local "Tenants" DbSet.
            //
            // Workaround: pull DISTINCT TenantIds from TenantOptimizationSummaries
            // (populated after every successful RunAsync call) — this list grows
            // as tenants get onboarded and optimized at least once. Brand new
            // tenants that have NEVER been optimized won't appear here until
            // their first manual run.
            //
            // For each tenant, resolve ResellerId (required by RunAsync) via:
            //   TenantPricingOverride (has ResellerId denormalised) — skip +
            //   log a warning if the tenant has no pricing override row.
            //
            // RECOMMENDED LONG-TERM FIX: add a lightweight local TenantMirror
            // table (TenantId, ResellerId, IsActive) populated by AuthService,
            // mirroring the existing ResellerMirror pattern — this removes the
            // need for the fallback chain below entirely.
            var tenantIds = await context.TenantOptimizationSummaries
                .Select(s => s.TenantId)
                .Distinct()
                .ToListAsync(stoppingToken);

            _logger.LogInformation(
                "OptimizationScheduledJob — found {Count} previously-optimized tenants",
                tenantIds.Count);

            var succeeded = 0;
            var failed = 0;
            var skipped = 0;

            foreach (var tenantId in tenantIds)
            {
                if (stoppingToken.IsCancellationRequested) break;

                try
                {
                    var resellerId = await ResolveResellerIdAsync(context, tenantId, stoppingToken);
                    if (resellerId is null)
                    {
                        skipped++;
                        _logger.LogWarning(
                            "OptimizationScheduledJob — skipping tenant {TenantId}: " +
                            "could not resolve ResellerId from TenantPricingOverride.",
                            tenantId);
                        continue;
                    }

                    // Fresh scope per tenant — keeps each DbContext short-lived
                    // and avoids one tenant's failure leaving stale tracked
                    // entities that could affect the next tenant's run.
                    using var tenantScope = _scopeFactory.CreateScope();
                    var orchestrator = tenantScope.ServiceProvider
                        .GetRequiredService<IOptimizationOrchestrator>();

                    await orchestrator.RunAsync(tenantId, resellerId.Value);
                    succeeded++;
                }
                catch (Exception ex)
                {
                    failed++;
                    _logger.LogError(ex,
                        "OptimizationScheduledJob — run failed for tenant {TenantId}. " +
                        "Continuing with remaining tenants.", tenantId);
                }
            }

            _logger.LogInformation(
                "OptimizationScheduledJob — cycle complete. {Succeeded} succeeded, " +
                "{Failed} failed, {Skipped} skipped (no resellerId found).",
                succeeded, failed, skipped);
        }

        /// <summary>
        /// Best-effort ResellerId resolution for a tenant, since no canonical
        /// Tenant→Reseller table exists locally in LicenseDbContext.
        ///
        /// Only source used: TenantPricingOverride (has ResellerId denormalised
        /// alongside TenantId). Tenants that have never had a pricing override
        /// set will have no row here and will be skipped by the caller.
        ///
        /// NOTE: Contract was considered as a second fallback source, but
        /// Contract/ContractAttachment belong to LPCS.ContractService's own
        /// DbContext — a separate microservice/database that LicenseDbContext
        /// has no project reference to. Cross-service data would need an HTTP
        /// call to ContractService, not a direct EF query.
        /// </summary>
        private static async Task<Guid?> ResolveResellerIdAsync(
            LicenseDbContext context, Guid tenantId, CancellationToken stoppingToken)
        {
            return await context.TenantPricingOverrides
                .Where(o => o.TenantId == tenantId)
                .Select(o => (Guid?)o.ResellerId)
                .FirstOrDefaultAsync(stoppingToken);
        }

        /// <summary>
        /// Determines how long to wait before the next run, based on the most
        /// recent ComputedAt across all TenantOptimizationSummary rows. This
        /// prevents a service restart from immediately re-running optimization
        /// for every tenant if the interval hasn't actually elapsed yet.
        /// </summary>
        private async Task<TimeSpan> GetTimeUntilNextRunAsync(
            TimeSpan interval, CancellationToken stoppingToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<LicenseDbContext>();

            try
            {
                var lastRun = await context.TenantOptimizationSummaries
                    .OrderByDescending(s => s.ComputedAt)
                    .Select(s => (DateTimeOffset?)s.ComputedAt)
                    .FirstOrDefaultAsync(stoppingToken);

                if (lastRun is null) return TimeSpan.Zero;   // never run — go now

                var elapsed = DateTimeOffset.UtcNow - lastRun.Value;
                var remaining = interval - elapsed;
                return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
            catch (Exception ex)
            {
                // Don't block the job forever if this query fails for any
                // reason — just run now and let the next cycle's timing be
                // based on THIS run's ComputedAt going forward.
                _logger.LogWarning(ex,
                    "OptimizationScheduledJob — could not determine last run time. Running now.");
                return TimeSpan.Zero;
            }
        }
    }
}
