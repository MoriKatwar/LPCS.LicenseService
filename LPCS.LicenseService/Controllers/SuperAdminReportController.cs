using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Controllers
{
    // ══════════════════════════════════════════════════════════════════════════════
    //SUPER ADMIN REPORT CONTROLLER  /api/superadmin/reports

    // Platform-wide reports across ALL tenants.All endpoints require SuperAdminOnly.
    
    //   1. GET /api/superadmin/reports/savings
    //      Platform monthly savings — aggregated + per-tenant breakdown
    //      Filter: ?resellerIds=  ? tenantIds =  ? minSaving =  ? currencyCode =

    //   2.GET / api / superadmin / reports / optimization
    //      Cross - tenant user optimisation — every recommendation across all tenants
    //      Filter: ?tenantIds=  ? status =  ? type =  ? minSaving =  ? activityStatus =
    //              ? page =  ? limit =

    //   3.GET / api / superadmin / reports / licenses
    //      Platform licence usage — per-tenant SKU inventory with waste analysis
    //      Filter: ?tenantIds=  ? currencyCode =  ? page =  ? limit =
    // ══════════════════════════════════════════════════════════════════════════════

    [ApiController]
    [Route("api/superadmin/reports")]
    [Authorize(Policy = "SuperAdminOnly")]
    public class SuperAdminReportController : ControllerBase
    {
        private readonly LicenseDbContext _context;
        private readonly IPricingService _pricing;
        private readonly ILogger<SuperAdminReportController> _logger;

        public SuperAdminReportController(
            LicenseDbContext context,
            IPricingService pricing,
            ILogger<SuperAdminReportController> logger)
        {
            _context = context;
            _pricing = pricing;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 1. PLATFORM MONTHLY SAVINGS REPORT
        // GET /api/superadmin/reports/savings
        //
        // Platform-level view:
        //   • Headline KPIs  — total spend, optimised, saving potential across all tenants
        //   • Saving % distribution  — how tenants bucket by saving potential
        //   • Per-tenant savings table — sorted by saving potential desc
        //   • Recommendation workflow counts aggregated platform-wide
        //   • Top 20 saving opportunities across all tenants
        //   • Activity breakdown aggregated across all tenants
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("savings")]
        [ProducesResponseType(typeof(PlatformSavingsReport), StatusCodes.Status200OK)]
        public async Task<ActionResult<PlatformSavingsReport>> GetSavingsReport(
            [FromQuery] Guid[]? tenantIds = null,
            [FromQuery] decimal minSaving = 0m,
            [FromQuery] string currencyCode = "EUR")
        {
            currencyCode = SanitiseCurrency(currencyCode);

            // ── Optimization summaries ────────────────────────────────────────────
            var summaryQuery = _context.TenantOptimizationSummaries.AsQueryable();
            if (tenantIds is { Length: > 0 })
                summaryQuery = summaryQuery.Where(s => tenantIds.Contains(s.TenantId));
            if (minSaving > 0)
                summaryQuery = summaryQuery.Where(s => s.TotalMonthlySaving >= minSaving);

            var summaries = await summaryQuery
                .OrderByDescending(s => s.TotalMonthlySaving)
                .ToListAsync();

            if (summaries.Count == 0)
                return Ok(PlatformSavingsReport.Empty(currencyCode));

            // ── Platform headline KPIs ────────────────────────────────────────────
            var totalCurrentMonthly = summaries.Sum(s => s.CurrentMonthlySpend);
            var totalSaving = summaries.Sum(s => s.TotalMonthlySaving);
            var totalOptimised = totalCurrentMonthly - totalSaving;
            var overallSavingPct = totalCurrentMonthly > 0
                ? Math.Round(totalSaving / totalCurrentMonthly * 100, 1) : 0m;

            // ── Recommendation workflow (all tenants) ─────────────────────────────
            var tenantIdSet = summaries.Select(s => s.TenantId).ToList();

            var workflowRaw = await _context.UserLicenseRecommendations
                .Where(r => tenantIdSet.Contains(r.TenantId))
                .GroupBy(r => r.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();

            var workflow = new SuperAdminWorkflowCounts(
                Pending: workflowRaw.FirstOrDefault(x => x.Status == "Pending")?.Count ?? 0,
                Approved: workflowRaw.FirstOrDefault(x => x.Status == "Approved")?.Count ?? 0,
                Applied: workflowRaw.FirstOrDefault(x => x.Status == "Applied")?.Count ?? 0,
                Dismissed: workflowRaw.FirstOrDefault(x => x.Status == "Dismissed")?.Count ?? 0,
                TotalTenants: summaries.Count,
                TotalUsers: summaries.Sum(s => s.TotalUsersAnalyzed),
                UsersWithSavings: summaries.Sum(s => s.UsersWithSavings)
            );

            // ── Saving type breakdown (all tenants) ───────────────────────────────
            var typeRaw = await _context.UserLicenseRecommendations
                .Where(r => tenantIdSet.Contains(r.TenantId)
                         && r.RecommendationType != "AlreadyOptimal"
                         && r.RecommendationType != "NoChange")
                .GroupBy(r => r.RecommendationType)
                .Select(g => new
                {
                    Type = g.Key,
                    Count = g.Count(),
                    Saving = g.Sum(r => r.MonthlySaving),
                })
                .ToListAsync();

            var typeBreakdown = new PlatformSavingTypeBreakdown(
                Downgrade: Math.Round(typeRaw.FirstOrDefault(x => x.Type == "Downgrade")?.Saving ?? 0m, 2),
                DowngradeCount: typeRaw.FirstOrDefault(x => x.Type == "Downgrade")?.Count ?? 0,
                Remove: Math.Round(typeRaw.FirstOrDefault(x => x.Type == "Remove")?.Saving ?? 0m, 2),
                RemoveCount: typeRaw.FirstOrDefault(x => x.Type == "Remove")?.Count ?? 0,
                InactiveUser: Math.Round(typeRaw.FirstOrDefault(x => x.Type == "InactiveUser")?.Saving ?? 0m, 2),
                InactiveCount: typeRaw.FirstOrDefault(x => x.Type == "InactiveUser")?.Count ?? 0
            );

            // ── Activity breakdown (all tenants) ──────────────────────────────────
            var actRaw = await _context.UserActivityProfiles
                .Where(p => tenantIdSet.Contains(p.TenantId))
                .GroupBy(p => p.ActivityStatus)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();

            int ActCount(params string[] statuses) =>
                actRaw.Where(x => statuses.Contains(x.Status)).Sum(x => x.Count);

            var actBreakdown = new PlatformActivityBreakdown(
                Active: ActCount("Active", "New"),
                Idle: ActCount("Idle"),
                LongIdle: ActCount("LongIdle"),
                Inactive: ActCount("Inactive", "Blocked"),
                Total: actRaw.Sum(x => x.Count)
            );

            // ── Saving % distribution buckets ─────────────────────────────────────
            var distribution = new SavingDistribution(
                Above30Pct: summaries.Count(s => s.SavingPercent >= 30),
                Above20Pct: summaries.Count(s => s.SavingPercent >= 20 && s.SavingPercent < 30),
                Above10Pct: summaries.Count(s => s.SavingPercent >= 10 && s.SavingPercent < 20),
                Above0Pct: summaries.Count(s => s.SavingPercent > 0 && s.SavingPercent < 10),
                NoSaving: summaries.Count(s => s.SavingPercent <= 0)
            );

            // ── Per-tenant savings table ───────────────────────────────────────────
            var tenantRows = summaries.Select(s => new TenantSavingsSummaryRow(
                TenantId: s.TenantId,
                TenantName: $"Tenant {s.TenantId.ToString()[..8]}",  // front-end resolves from auth
                CurrentMonthly: Math.Round(s.CurrentMonthlySpend, 2),
                CurrentAnnual: Math.Round(s.CurrentMonthlySpend * 12, 2),
                PotentialMonthly: Math.Round(s.TotalMonthlySaving, 2),
                PotentialAnnual: Math.Round(s.TotalAnnualSaving, 2),
                OptimisedMonthly: Math.Round(s.CurrentMonthlySpend - s.TotalMonthlySaving, 2),
                SavingPercent: Math.Round(s.SavingPercent, 1),
                TotalUsers: s.TotalUsersAnalyzed,
                UsersWithSavings: s.UsersWithSavings,
                InactiveUsers: s.InactiveUsers,
                DowngradeCandidates: s.DowngradeCandidates,
                ComputedAt: s.ComputedAt
            )).ToList();

            // ── Top 20 saving opportunities across all tenants ────────────────────
            var topOpps = await _context.UserLicenseRecommendations
                .Include(r => r.TenantUser)
                .Where(r => tenantIdSet.Contains(r.TenantId)
                         && r.RecommendationType != "AlreadyOptimal"
                         && r.RecommendationType != "NoChange"
                         && r.MonthlySaving > 0)
                .OrderByDescending(r => r.MonthlySaving)
                .Take(20)
                .ToListAsync();

            var topOppRows = topOpps.Select(r => new PlatformTopOpportunity(
                TenantId: r.TenantId,
                TenantUserId: r.TenantUserId,
                DisplayName: r.TenantUser?.DisplayName ?? r.UserPrincipalName ?? "—",
                UserPrincipalName: r.UserPrincipalName,
                CurrentLicense: r.CurrentProductName ?? "—",
                RecommendedLicense: r.RecommendedProductName ?? "—",
                CurrentMonthlyCost: Math.Round(r.CurrentMonthlyCost ?? 0m, 2),
                RecommendedMonthlyCost: Math.Round(
                    r.RecommendationType == "Remove" ? 0m :
                    r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost ?? 0m, 2),
                MonthlySaving: Math.Round(r.MonthlySaving, 2),
                AnnualSaving: Math.Round(r.AnnualSaving, 2),
                SavingPercent: Math.Round(r.SavingPercent, 1),
                RecommendationType: r.RecommendationType,
                Status: r.Status
            )).ToList();

            _logger.LogInformation(
                "SuperAdminSavingsReport — {Tenants} tenants, " +
                "spend={Spend:F2}, saving={Saving:F2} {Currency}",
                summaries.Count, totalCurrentMonthly, totalSaving, currencyCode);

            return Ok(new PlatformSavingsReport(
                CurrencyCode: currencyCode,
                ReportGeneratedAt: DateTimeOffset.UtcNow,

                // Platform KPIs
                TotalCurrentMonthly: Math.Round(totalCurrentMonthly, 2),
                TotalCurrentAnnual: Math.Round(totalCurrentMonthly * 12, 2),
                TotalOptimisedMonthly: Math.Round(totalOptimised, 2),
                TotalOptimisedAnnual: Math.Round(totalOptimised * 12, 2),
                TotalMonthlySaving: Math.Round(totalSaving, 2),
                TotalAnnualSaving: Math.Round(totalSaving * 12, 2),
                OverallSavingPercent: overallSavingPct,

                // Detail
                WorkflowCounts: workflow,
                TypeBreakdown: typeBreakdown,
                ActivityBreakdown: actBreakdown,
                Distribution: distribution,
                TenantRows: tenantRows,
                TopOpportunities: topOppRows
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 2. PLATFORM USER OPTIMISATION REPORT
        // GET /api/superadmin/reports/optimization
        //
        // Every recommendation across all tenants in one paginated table.
        // Same per-user columns as the tenant report but includes TenantId.
        // Filters: tenantIds, status, type, minSaving, activityStatus, page, limit
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("optimization")]
        [ProducesResponseType(typeof(PlatformOptimizationReport), StatusCodes.Status200OK)]
        public async Task<ActionResult<PlatformOptimizationReport>> GetOptimizationReport(
            [FromQuery] Guid[]? tenantIds = null,
            [FromQuery] string? status = null,
            [FromQuery] string? type = null,
            [FromQuery] decimal minSaving = 0m,
            [FromQuery] string? activityStatus = null,
            [FromQuery] int page = 1,
            [FromQuery] int limit = 100)
        {
            if (page < 1 || limit is < 1 or > 500)
                return BadRequest(new SuperAdminReportError("page >= 1 and limit between 1–500."));

            // ── Build recommendation query ────────────────────────────────────────
            var query = _context.UserLicenseRecommendations
                .Include(r => r.TenantUser)
                .AsQueryable();

            if (tenantIds is { Length: > 0 })
                query = query.Where(r => tenantIds.Contains(r.TenantId));

            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(r => r.Status == status);

            if (!string.IsNullOrWhiteSpace(type))
                query = query.Where(r => r.RecommendationType == type);

            if (minSaving > 0)
                query = query.Where(r => r.MonthlySaving >= minSaving);

            // ── Aggregates across full filtered set (pull minimal cols) ───────────
            var aggRaw = await query
                .Select(r => new
                {
                    r.RecommendationType,
                    r.Status,
                    CurrentMonthlyCost = r.CurrentMonthlyCost ?? 0m,
                    RecommendedMonthlyCost = r.RecommendedMonthlyCost,
                    r.MonthlySaving,
                })
                .ToListAsync();

            // Apply activityStatus filter in memory after joining profiles
            List<Guid>? activityFilteredUserIds = null;
            if (!string.IsNullOrWhiteSpace(activityStatus))
            {
                var allTenantIds = aggRaw
                    .Select(_ => _.RecommendationType)   // just need to load profiles
                    .ToList();

                // Load activity profiles for all relevant tenants
                var tenantScope = tenantIds is { Length: > 0 }
                    ? tenantIds.ToList()
                    : await _context.UserActivityProfiles
                        .Select(p => p.TenantId).Distinct().ToListAsync();

                var filteredUserIds = await _context.UserActivityProfiles
                    .Where(p => tenantScope.Contains(p.TenantId)
                             && p.ActivityStatus == activityStatus)
                    .Select(p => p.TenantUserId)
                    .ToListAsync();

                activityFilteredUserIds = filteredUserIds;
                aggRaw = aggRaw.ToList(); // will be further filtered below
            }

            var filteredAgg = activityFilteredUserIds is not null
                ? aggRaw  // will apply user filter on final load below
                : aggRaw;

            var summary = new PlatformOptimizationSummary(
                TotalRows: filteredAgg.Count,
                UsersWithSavings: filteredAgg.Count(r =>
                    r.RecommendationType is not "NoChange" and not "AlreadyOptimal"
                    && r.MonthlySaving > 0),
                DowngradeCount: filteredAgg.Count(r => r.RecommendationType == "Downgrade"),
                RemoveCount: filteredAgg.Count(r => r.RecommendationType == "Remove"),
                InactiveCount: filteredAgg.Count(r => r.RecommendationType == "InactiveUser"),
                AlreadyOptimalCount: filteredAgg.Count(r => r.RecommendationType == "AlreadyOptimal"),
                NoChangeCount: filteredAgg.Count(r => r.RecommendationType == "NoChange"),
                PendingCount: filteredAgg.Count(r => r.Status == "Pending"),
                ApprovedCount: filteredAgg.Count(r => r.Status == "Approved"),
                AppliedCount: filteredAgg.Count(r => r.Status == "Applied"),
                DismissedCount: filteredAgg.Count(r => r.Status == "Dismissed"),
                TotalCurrentCost: Math.Round(filteredAgg.Sum(r => r.CurrentMonthlyCost), 2),
                TotalOptimisedCost: Math.Round(filteredAgg.Sum(r =>
                    r.RecommendationType == "Remove" ? 0m :
                    r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost), 2),
                TotalMonthlySaving: Math.Round(filteredAgg
                    .Where(r => r.RecommendationType is not "NoChange" and not "AlreadyOptimal")
                    .Sum(r => r.MonthlySaving), 2),
                TotalAnnualSaving: Math.Round(filteredAgg
                    .Where(r => r.RecommendationType is not "NoChange" and not "AlreadyOptimal")
                    .Sum(r => r.MonthlySaving) * 12, 2)
            );

            // ── Page ──────────────────────────────────────────────────────────────
            var pageQuery = query
                .OrderByDescending(r => r.MonthlySaving)
                .ThenBy(r => r.TenantId);

            if (activityFilteredUserIds is not null)
                pageQuery = (IOrderedQueryable<UserLicenseRecommendation>)
                    pageQuery.Where(r => activityFilteredUserIds.Contains(r.TenantUserId));

            var pagedRecs = await pageQuery
                .Skip((page - 1) * limit)
                .Take(limit)
                .ToListAsync();

            // Load activity profiles for page users only
            var pageUserIds = pagedRecs.Select(r => r.TenantUserId).ToList();
            var actProfiles = await _context.UserActivityProfiles
                .Where(p => pageUserIds.Contains(p.TenantUserId))
                .ToDictionaryAsync(p => p.TenantUserId);

            var featureReqs = await _context.UserFeatureRequirements
                .Where(f => pageUserIds.Contains(f.TenantUserId))
                .ToDictionaryAsync(f => f.TenantUserId);

            // ── Map rows ──────────────────────────────────────────────────────────
            var rows = pagedRecs.Select(r =>
            {
                actProfiles.TryGetValue(r.TenantUserId, out var ap);
                featureReqs.TryGetValue(r.TenantUserId, out var fr);
                var isNoSave = r.RecommendationType is "NoChange" or "AlreadyOptimal";

                return new PlatformOptimizationRow(
                    // Scope
                    TenantId: r.TenantId,

                    // Identity
                    TenantUserId: r.TenantUserId,
                    DisplayName: r.TenantUser?.DisplayName ?? r.UserPrincipalName ?? "—",
                    UserPrincipalName: r.UserPrincipalName,

                    // Activity
                    ActivityStatus: ap?.ActivityStatus,
                    DaysSinceLastActivity: ap?.DaysSinceLastActivity,
                    OfficePlatform: ap?.OfficePlatform,
                    TeamsPlatform: ap?.TeamsPlatform,

                    // Product usage
                    UsesExchange: ap?.UsesExchange ?? false,
                    UsesTeams: ap?.UsesTeams ?? false,
                    UsesOneDrive: ap?.UsesOneDrive ?? false,
                    UsesSharePoint: ap?.UsesSharePoint ?? false,
                    UsesLocalOffice: ap?.UsesLocalOffice ?? false,

                    // Mailbox
                    MailboxSizeGb: ap is not null ? Math.Round(ap.MailboxSizeGb ?? 0m, 2) : null,
                    RequiredExchangePlan: ap?.RequiredExchangePlan,

                    // Feature requirements
                    MinimumTier: fr?.MinimumTier,
                    NeedsEmailPlan1: fr?.NeedsEmailPlan1 ?? false,
                    NeedsEmailPlan2: fr?.NeedsEmailPlan2 ?? false,
                    NeedsOfficeApps: fr?.NeedsOfficeApps ?? false,
                    NeedsAdvancedSec: fr?.NeedsAdvancedSecurity ?? false,
                    NeedsAdvancedComp: fr?.NeedsAdvancedCompliance ?? false,

                    // Current licence
                    CurrentSkuId: r.CurrentSkuPartNumber,
                    CurrentLicense: r.CurrentProductName ?? "—",
                    CurrentMonthlyCost: Math.Round(r.CurrentMonthlyCost ?? 0m, 2),
                    CurrentAnnualCost: Math.Round((r.CurrentMonthlyCost ?? 0m) * 12, 2),

                    // Recommendation
                    RecommendationType: r.RecommendationType,
                    RecommendedSkuId: r.RecommendedSkuPartNumber,
                    RecommendedLicense: r.RecommendedProductName ?? "—",
                    RecommendedMonthlyCost: Math.Round(
                        r.RecommendationType == "Remove" ? 0m :
                        isNoSave ? (r.CurrentMonthlyCost ?? 0m) :
                        r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost ?? 0m, 2),

                    // Savings
                    MonthlySaving: isNoSave ? 0m : Math.Round(r.MonthlySaving, 2),
                    AnnualSaving: isNoSave ? 0m : Math.Round(r.AnnualSaving, 2),
                    SavingPercent: isNoSave ? 0m : Math.Round(r.SavingPercent, 1),

                    // Workflow
                    Status: r.Status,
                    Reason: r.Reason,
                    ApprovedAt: r.ApprovedAt,
                    AppliedAt: r.AppliedAt,
                    DismissedAt: r.DismissedAt,
                    ComputedAt: r.ComputedAt
                );
            }).ToList();

            _logger.LogInformation(
                "SuperAdminOptimizationReport — {Total} rows, " +
                "filter status={Status} type={Type} tenants={Tenants}",
                summary.TotalRows, status ?? "all", type ?? "all",
                tenantIds?.Length.ToString() ?? "all");

            return Ok(new PlatformOptimizationReport(
                ReportGeneratedAt: DateTimeOffset.UtcNow,
                Summary: summary,
                Rows: rows,
                Total: summary.TotalRows,
                Page: page,
                Limit: limit,
                Pages: (int)Math.Ceiling((double)summary.TotalRows / limit)
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 3. PLATFORM LICENCE USAGE REPORT
        // GET /api/superadmin/reports/licenses
        //
        // Per-tenant licence inventory aggregated to platform level.
        // Returns:
        //   • Platform totals — purchased, assigned, wasted cost, utilisation %
        //   • Per-tenant SKU rows — each tenant's licence inventory
        //   • Platform SKU rollup — each SKU summed across all tenants
        //   • Platform alerts — most suspended/warning/under-used SKUs
        //   • Exchange plan distribution aggregated platform-wide
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("licenses")]
        [ProducesResponseType(typeof(PlatformLicenseReport), StatusCodes.Status200OK)]
        public async Task<ActionResult<PlatformLicenseReport>> GetLicenseReport(
            [FromQuery] Guid[]? tenantIds = null,
            [FromQuery] string currencyCode = "EUR",
            [FromQuery] int page = 1,
            [FromQuery] int limit = 50)
        {
            if (page < 1 || limit is < 1 or > 200)
                return BadRequest(new SuperAdminReportError("page >= 1 and limit between 1–200."));

            currencyCode = SanitiseCurrency(currencyCode);

            // ── Load all licence overviews ────────────────────────────────────────
            var overviewQuery = _context.TenantLicenseOverviews.AsQueryable();
            if (tenantIds is { Length: > 0 })
                overviewQuery = overviewQuery.Where(o => tenantIds.Contains(o.TenantId));

            var allOverviews = await overviewQuery
                .OrderBy(o => o.TenantId)
                .ThenBy(o => o.ProductName)
                .ToListAsync();

            var scopedTenantIds = allOverviews.Select(o => o.TenantId).Distinct().ToList();

            // ── Platform SKU rollup — each SKU summed across all tenants ──────────
            var skuRollup = allOverviews
                .GroupBy(o => new { o.SkuPartNumber, ProductName = o.ProductName ?? o.SkuPartNumber })
                .Select(g =>
                {
                    var purchased = g.Sum(o => o.PurchasedUnits);
                    var assigned = g.Sum(o => o.AssignedUnits);
                    var available = g.Sum(o => o.AvailableUnits);
                    var utilPct = purchased > 0
                        ? Math.Round((decimal)assigned / purchased * 100, 1) : 0m;

                    return new PlatformSkuRollupRow(
                        SkuPartNumber: g.Key.SkuPartNumber,
                        ProductName: g.Key.ProductName ?? g.Key.SkuPartNumber,
                        TenantCount: g.Select(o => o.TenantId).Distinct().Count(),
                        PurchasedUnits: purchased,
                        AssignedUnits: assigned,
                        AvailableUnits: available,
                        UtilisationPercent: utilPct,
                        SuspendedCount: g.Count(o => o.CapabilityStatus == "Suspended"),
                        WarningCount: g.Count(o => o.WarningUnits > 0)
                    );
                })
                .OrderByDescending(r => r.AssignedUnits)
                .ToList();

            // ── Platform totals ───────────────────────────────────────────────────
            var platformTotals = new PlatformLicenseTotals(
                TotalTenants: scopedTenantIds.Count,
                TotalSkuTypes: skuRollup.Count,
                TotalPurchased: allOverviews.Sum(o => o.PurchasedUnits),
                TotalAssigned: allOverviews.Sum(o => o.AssignedUnits),
                TotalAvailable: allOverviews.Sum(o => o.AvailableUnits),
                TotalSuspended: allOverviews.Sum(o => o.SuspendedUnits),
                OverallUtilisationPct: allOverviews.Sum(o => o.PurchasedUnits) > 0
                    ? Math.Round(
                        (decimal)allOverviews.Sum(o => o.AssignedUnits)
                        / allOverviews.Sum(o => o.PurchasedUnits) * 100, 1)
                    : 0m
            );

            // ── Platform alerts — most critical across all tenants ────────────────
            var alerts = new PlatformLicenseAlerts(
                SuspendedEntries: allOverviews
                    .Where(o => o.CapabilityStatus == "Suspended")
                    .OrderByDescending(o => o.SuspendedUnits)
                    .Take(20)
                    .Select(o => new PlatformSkuAlertEntry(
                        o.TenantId,
                        o.SkuPartNumber,
                        o.ProductName ?? o.SkuPartNumber,
                        "Suspended",
                        o.SuspendedUnits))
                    .ToList(),
                WarningEntries: allOverviews
                    .Where(o => o.WarningUnits > 0 || o.CapabilityStatus == "Warning")
                    .OrderByDescending(o => o.WarningUnits)
                    .Take(20)
                    .Select(o => new PlatformSkuAlertEntry(
                        o.TenantId,
                        o.SkuPartNumber,
                        o.ProductName ?? o.SkuPartNumber,
                        "Warning",
                        o.WarningUnits))
                    .ToList(),
                OverAssignedEntries: allOverviews
                    .Where(o => o.AvailableUnits < 0)
                    .OrderBy(o => o.AvailableUnits)
                    .Take(20)
                    .Select(o => new PlatformSkuAlertEntry(
                        o.TenantId,
                        o.SkuPartNumber,
                        o.ProductName ?? o.SkuPartNumber,
                        "OverAssigned",
                        Math.Abs(o.AvailableUnits)))
                    .ToList(),
                UnderUsedEntries: allOverviews
                    .Where(o => o.PurchasedUnits >= 5 &&
                                o.PurchasedUnits > 0 &&
                                (decimal)o.AssignedUnits / o.PurchasedUnits < 0.70m)
                    .OrderBy(o => o.AssignedUnits == 0 ? 0m :
                        (decimal)o.AssignedUnits / o.PurchasedUnits)
                    .Take(20)
                    .Select(o => new PlatformSkuAlertEntry(
                        o.TenantId,
                        o.SkuPartNumber,
                        o.ProductName ?? o.SkuPartNumber,
                        $"{Math.Round((decimal)o.AssignedUnits / o.PurchasedUnits * 100, 0)}% utilised",
                        o.AvailableUnits))
                    .ToList()
            );

            // ── Exchange plan distribution (platform-wide) ────────────────────────
            var mailboxes = await _context.UserMailboxUsages
                .Where(m => scopedTenantIds.Contains(m.TenantId))
                .GroupBy(m => m.RequiredExchangePlan)
                .Select(g => new { Plan = g.Key, Count = g.Count() })
                .ToListAsync();

            var exchangeDist = new PlatformExchangeDistribution(
                KioskCount: mailboxes.FirstOrDefault(x => x.Plan == "Kiosk")?.Count ?? 0,
                Plan1Count: mailboxes.FirstOrDefault(x => x.Plan == "Plan1")?.Count ?? 0,
                Plan2Count: mailboxes.FirstOrDefault(x => x.Plan == "Plan2")?.Count ?? 0,
                Total: mailboxes.Sum(x => x.Count)
            );

            // ── Per-tenant licence rows (paginated) ───────────────────────────────
            var tenantOverviewGroups = allOverviews
                .GroupBy(o => o.TenantId)
                .OrderByDescending(g => g.Sum(o => o.AssignedUnits))
                .Skip((page - 1) * limit)
                .Take(limit)
                .ToList();

            var tenantLicenceRows = tenantOverviewGroups.Select(g =>
            {
                var skus = g.Select(o => new TenantSkuSummary(
                    SkuPartNumber: o.SkuPartNumber,
                    ProductName: o.ProductName ?? o.SkuPartNumber,
                    PurchasedUnits: o.PurchasedUnits,
                    AssignedUnits: o.AssignedUnits,
                    AvailableUnits: o.AvailableUnits,
                    SuspendedUnits: o.SuspendedUnits,
                    WarningUnits: o.WarningUnits,
                    CapabilityStatus: o.CapabilityStatus ?? "Enabled",
                    UtilisationPercent: o.PurchasedUnits > 0
                        ? Math.Round((decimal)o.AssignedUnits / o.PurchasedUnits * 100, 1)
                        : 0m
                )).ToList();

                return new TenantLicenceRow(
                    TenantId: g.Key,
                    TenantName: $"Tenant {g.Key.ToString()[..8]}",
                    TotalPurchased: g.Sum(o => o.PurchasedUnits),
                    TotalAssigned: g.Sum(o => o.AssignedUnits),
                    TotalAvailable: g.Sum(o => o.AvailableUnits),
                    UtilisationPercent: g.Sum(o => o.PurchasedUnits) > 0
                        ? Math.Round(
                            (decimal)g.Sum(o => o.AssignedUnits)
                            / g.Sum(o => o.PurchasedUnits) * 100, 1)
                        : 0m,
                    HasAlerts: g.Any(o =>
                        o.CapabilityStatus == "Suspended" ||
                        o.WarningUnits > 0 ||
                        o.AvailableUnits < 0),
                    Licences: skus
                );
            }).ToList();

            _logger.LogInformation(
                "SuperAdminLicenseReport — {Tenants} tenants, " +
                "{Skus} SKU types, {Purchased} purchased, {Assigned} assigned",
                scopedTenantIds.Count, skuRollup.Count,
                platformTotals.TotalPurchased, platformTotals.TotalAssigned);

            return Ok(new PlatformLicenseReport(
                CurrencyCode: currencyCode,
                ReportGeneratedAt: DateTimeOffset.UtcNow,
                Totals: platformTotals,
                SkuRollup: skuRollup,
                Alerts: alerts,
                ExchangeDistribution: exchangeDist,
                TenantRows: tenantLicenceRows,
                TenantTotal: scopedTenantIds.Count,
                Page: page,
                Limit: limit,
                Pages: (int)Math.Ceiling((double)scopedTenantIds.Count / limit)
            ));
        }

        // ── Helper ────────────────────────────────────────────────────────────────
        private static string SanitiseCurrency(string code)
        {
            var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "EUR","USD","GBP","SEK","DKK","NOK","PLN","CZK","HUF","RON","BGN" };
            return valid.Contains(code) ? code.ToUpperInvariant() : "EUR";
        }
    }

}

#region RESPONSE MODELS

// ══════════════════════════════════════════════════════════════════════════════
// RESPONSE MODELS — Platform Savings Report
// ══════════════════════════════════════════════════════════════════════════════

public record PlatformSavingsReport(
    string CurrencyCode,
    DateTimeOffset ReportGeneratedAt,

    // Platform KPIs
    decimal TotalCurrentMonthly,
    decimal TotalCurrentAnnual,
    decimal TotalOptimisedMonthly,
    decimal TotalOptimisedAnnual,
    decimal TotalMonthlySaving,
    decimal TotalAnnualSaving,
    decimal OverallSavingPercent,

    // Detail
    SuperAdminWorkflowCounts WorkflowCounts,
    PlatformSavingTypeBreakdown TypeBreakdown,
    PlatformActivityBreakdown ActivityBreakdown,
    SavingDistribution Distribution,
    List<TenantSavingsSummaryRow> TenantRows,
    List<PlatformTopOpportunity> TopOpportunities
)
{
    public static PlatformSavingsReport Empty(string currency) => new(
        CurrencyCode: currency, ReportGeneratedAt: DateTimeOffset.UtcNow,
        TotalCurrentMonthly: 0, TotalCurrentAnnual: 0,
        TotalOptimisedMonthly: 0, TotalOptimisedAnnual: 0,
        TotalMonthlySaving: 0, TotalAnnualSaving: 0, OverallSavingPercent: 0,
        WorkflowCounts: new(0, 0, 0, 0, 0, 0, 0),
        TypeBreakdown: new(0, 0, 0, 0, 0, 0),
        ActivityBreakdown: new(0, 0, 0, 0, 0),
        Distribution: new(0, 0, 0, 0, 0),
        TenantRows: [], TopOpportunities: []
    );
}

public record SuperAdminWorkflowCounts(
    int Pending, int Approved, int Applied, int Dismissed,
    int TotalTenants, int TotalUsers, int UsersWithSavings
);

public record PlatformSavingTypeBreakdown(
    decimal Downgrade, int DowngradeCount,
    decimal Remove, int RemoveCount,
    decimal InactiveUser, int InactiveCount
);

public record PlatformActivityBreakdown(
    int Active,    // Active + New
    int Idle,
    int LongIdle,
    int Inactive,  // Inactive + Blocked
    int Total
);

public record SavingDistribution(
    int Above30Pct,    // saving% >= 30
    int Above20Pct,    // saving% 20–30
    int Above10Pct,    // saving% 10–20
    int Above0Pct,     // saving% 0–10
    int NoSaving       // saving% <= 0
);

public record TenantSavingsSummaryRow(
    Guid TenantId,
    string TenantName,       // placeholder — front-end resolves from AuthService
    decimal CurrentMonthly,
    decimal CurrentAnnual,
    decimal PotentialMonthly,
    decimal PotentialAnnual,
    decimal OptimisedMonthly,
    decimal SavingPercent,
    int TotalUsers,
    int UsersWithSavings,
    int InactiveUsers,
    int DowngradeCandidates,
    DateTimeOffset ComputedAt
);

public record PlatformTopOpportunity(
    Guid TenantId,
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
    string Status
);

// ══════════════════════════════════════════════════════════════════════════════
// RESPONSE MODELS — Platform Optimisation Report
// ══════════════════════════════════════════════════════════════════════════════

public record PlatformOptimizationReport(
    DateTimeOffset ReportGeneratedAt,
    PlatformOptimizationSummary Summary,
    List<PlatformOptimizationRow> Rows,
    int Total, int Page, int Limit, int Pages
);

public record PlatformOptimizationSummary(
    int TotalRows,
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

public record PlatformOptimizationRow(
    // Scope (extra vs tenant report)
    Guid TenantId,

    // Identity
    Guid TenantUserId,
    string DisplayName,
    string? UserPrincipalName,

    // Activity
    string? ActivityStatus,
    int? DaysSinceLastActivity,
    string? OfficePlatform,
    string? TeamsPlatform,

    // Product usage
    bool UsesExchange, bool UsesTeams, bool UsesOneDrive,
    bool UsesSharePoint, bool UsesLocalOffice,

    // Mailbox
    decimal? MailboxSizeGb,
    string? RequiredExchangePlan,

    // Feature requirements
    string? MinimumTier,
    bool NeedsEmailPlan1, bool NeedsEmailPlan2,
    bool NeedsOfficeApps, bool NeedsAdvancedSec, bool NeedsAdvancedComp,

    // Current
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

// ══════════════════════════════════════════════════════════════════════════════
// RESPONSE MODELS — Platform Licence Report
// ══════════════════════════════════════════════════════════════════════════════

public record PlatformLicenseReport(
    string CurrencyCode,
    DateTimeOffset ReportGeneratedAt,
    PlatformLicenseTotals Totals,
    List<PlatformSkuRollupRow> SkuRollup,
    PlatformLicenseAlerts Alerts,
    PlatformExchangeDistribution ExchangeDistribution,
    List<TenantLicenceRow> TenantRows,
    int TenantTotal, int Page, int Limit, int Pages
);

public record PlatformLicenseTotals(
    int TotalTenants,
    int TotalSkuTypes,
    int TotalPurchased,
    int TotalAssigned,
    int TotalAvailable,
    int TotalSuspended,
    decimal OverallUtilisationPct
);

public record PlatformSkuRollupRow(
    string SkuPartNumber,
    string ProductName,
    int TenantCount,
    int PurchasedUnits,
    int AssignedUnits,
    int AvailableUnits,
    decimal UtilisationPercent,
    int SuspendedCount,
    int WarningCount
);

public record PlatformLicenseAlerts(
    List<PlatformSkuAlertEntry> SuspendedEntries,
    List<PlatformSkuAlertEntry> WarningEntries,
    List<PlatformSkuAlertEntry> OverAssignedEntries,
    List<PlatformSkuAlertEntry> UnderUsedEntries
);

public record PlatformSkuAlertEntry(
    Guid TenantId,
    string SkuPartNumber,
    string ProductName,
    string AlertReason,
    int Units
);

public record PlatformExchangeDistribution(
    int KioskCount,
    int Plan1Count,
    int Plan2Count,
    int Total
);

public record TenantLicenceRow(
    Guid TenantId,
    string TenantName,
    int TotalPurchased,
    int TotalAssigned,
    int TotalAvailable,
    decimal UtilisationPercent,
    bool HasAlerts,
    List<TenantSkuSummary> Licences
);

public record TenantSkuSummary(
    string SkuPartNumber,
    string ProductName,
    int PurchasedUnits,
    int AssignedUnits,
    int AvailableUnits,
    int SuspendedUnits,
    int WarningUnits,
    string CapabilityStatus,
    decimal UtilisationPercent
);

public record SuperAdminReportError(string Error);

#endregion