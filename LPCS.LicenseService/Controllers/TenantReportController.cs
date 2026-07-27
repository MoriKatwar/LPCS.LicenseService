using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Controllers
{
    //══════════════════════════════════════════════════════════════════════════════
    //TENANT REPORT CONTROLLER  /api/reports/tenant

    //Three self-contained report endpoints — all scoped to a single tenant.

    //  1. GET /api/reports/tenant/{tenantId}/savings
    //     Monthly savings report — current vs optimised spend, saving potential,
    //     per-recommendation-type breakdown, top savings opportunities.

    //  2. GET /api/reports/tenant/{tenantId}/optimization
    //     User optimisation report — full per-user table with current licence,
    //     recommendation, saving, activity status, reason.
    //     Filter: ?status=Pending|Approved|Applied|Dismissed
    //             ?type=Downgrade|Remove|InactiveUser|AlreadyOptimal|NoChange
    //             ?minSaving=0

    //  3. GET /api/reports/tenant/{tenantId}/licenses
    //     Licence usage report — per-SKU inventory (purchased/assigned/available),
    //     cost per SKU, waste analysis, mailbox/exchange plan distribution.

    //Auth:  CanViewOptimization policy for savings + optimisation reports
    //       CanViewLicenses policy for licence usage report
    //══════════════════════════════════════════════════════════════════════════════

    [ApiController]
    [Route("api/reports/tenant")]
    [Authorize]
    public class TenantReportController : ControllerBase
    {
        private readonly LicenseDbContext _context;
        private readonly IPricingService _pricing;
        private readonly ILogger<TenantReportController> _logger;

        public TenantReportController(
            LicenseDbContext context,
            IPricingService pricing,
            ILogger<TenantReportController> logger)
        {
            _context = context;
            _pricing = pricing;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 1. MONTHLY SAVINGS REPORT
        // GET /api/reports/tenant/{tenantId}/savings
        //
        // Returns:
        //   • Header KPIs — current spend, optimised spend, saving potential
        //   • Saving breakdown by recommendation type
        //   • Recommendation workflow status counts
        //   • Top 20 users by saving potential (with full licence detail)
        //   • Activity breakdown that drives the saving opportunity
        //   • Monthly + annual projections
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("{tenantId:guid}/savings")]
        [ProducesResponseType(typeof(MonthlySavingsReport), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ReportError), StatusCodes.Status404NotFound)]
        public async Task<ActionResult<MonthlySavingsReport>> GetSavingsReport(
            Guid tenantId,
            [FromQuery] Guid resellerId,
            [FromQuery] string currencyCode = "EUR")
        {
            currencyCode = SanitiseCurrency(currencyCode);

            // ── Optimization summary ──────────────────────────────────────────────
            var summary = await _context.TenantOptimizationSummaries
                .FirstOrDefaultAsync(s => s.TenantId == tenantId);

            if (summary is null)
                return NotFound(new ReportError(
                    "No optimisation data found. Run POST /api/optimization/run first."));

            // ── Per-user recommendations ──────────────────────────────────────────
            var recs = await _context.UserLicenseRecommendations
                .Include(r => r.TenantUser)
                .Where(r => r.TenantId == tenantId)
                .OrderByDescending(r => r.MonthlySaving)
                .ToListAsync();

            // ── Saving breakdown by type ──────────────────────────────────────────
            var actionable = recs
                .Where(r => r.RecommendationType is "Downgrade" or "Remove" or "InactiveUser")
                .ToList();

            var breakdown = new SavingBreakdownDetail(
                Downgrade: RoundSum(actionable, "Downgrade"),
                DowngradeCount: CountType(actionable, "Downgrade"),
                Remove: RoundSum(actionable, "Remove"),
                RemoveCount: CountType(actionable, "Remove"),
                InactiveUser: RoundSum(actionable, "InactiveUser"),
                InactiveUserCount: CountType(actionable, "InactiveUser"),
                TotalMonthly: Math.Round(actionable.Sum(r => r.MonthlySaving), 2),
                TotalAnnual: Math.Round(actionable.Sum(r => r.AnnualSaving), 2)
            );

            // ── Workflow status counts ────────────────────────────────────────────
            var workflow = new WorkflowStatusCounts(
                Pending: recs.Count(r => r.Status == "Pending"),
                Approved: recs.Count(r => r.Status == "Approved"),
                Applied: recs.Count(r => r.Status == "Applied"),
                Dismissed: recs.Count(r => r.Status == "Dismissed"),
                AlreadyOptimal: recs.Count(r => r.RecommendationType == "AlreadyOptimal"),
                NoChange: recs.Count(r => r.RecommendationType == "NoChange")
            );

            // ── Activity breakdown ────────────────────────────────────────────────
            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToListAsync();

            var totalUsers = await _context.TenantUsers
                .CountAsync(u => u.TenantId == tenantId);

            var activity = new ActivityBreakdown(
                // Active = Active + New
                Active: profiles.Count(p => p.ActivityStatus is "Active" or "New"),
                Idle: profiles.Count(p => p.ActivityStatus == "Idle"),
                LongIdle: profiles.Count(p => p.ActivityStatus == "LongIdle"),
                // Inactive = Inactive + Blocked
                Inactive: profiles.Count(p => p.ActivityStatus is "Inactive" or "Blocked"),
                Total: totalUsers
            );

            // ── Top 20 savings opportunities ──────────────────────────────────────
            var topSavers = actionable
                .Take(20)
                .Select(r => new SavingsOpportunityRow(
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
                    Status: r.Status,
                    Reason: r.Reason
                ))
                .ToList();

            // ── Headline KPIs ─────────────────────────────────────────────────────
            var currentMonthly = Math.Round(summary.CurrentMonthlySpend, 2);
            var saving = Math.Round(summary.TotalMonthlySaving, 2);
            var optimisedMonthly = Math.Round(currentMonthly - saving, 2);

            _logger.LogInformation(
                "SavingsReport — tenant {TenantId}: spend={Spend:F2}, saving={Saving:F2} {Currency}",
                tenantId, currentMonthly, saving, currencyCode);

            return Ok(new MonthlySavingsReport(
                TenantId: tenantId,
                CurrencyCode: currencyCode,
                ReportGeneratedAt: DateTimeOffset.UtcNow,
                LastOptimisationRun: summary.ComputedAt,

                // Headline KPIs
                CurrentMonthlySpend: currentMonthly,
                CurrentAnnualSpend: Math.Round(currentMonthly * 12, 2),
                OptimisedMonthlySpend: optimisedMonthly,
                OptimisedAnnualSpend: Math.Round(optimisedMonthly * 12, 2),
                PotentialMonthlySaving: saving,
                PotentialAnnualSaving: Math.Round(summary.TotalAnnualSaving, 2),
                SavingPercent: Math.Round(summary.SavingPercent, 1),

                // Context
                TotalUsersAnalyzed: summary.TotalUsersAnalyzed,
                UsersWithSavings: summary.UsersWithSavings,
                InactiveUsers: summary.InactiveUsers,
                DowngradeCandidates: summary.DowngradeCandidates,
                AlreadyOptimal: summary.AlreadyOptimal,

                // Detail
                BreakdownByType: breakdown,
                WorkflowStatus: workflow,
                ActivityBreakdown: activity,
                TopOpportunities: topSavers
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 2. USER OPTIMISATION REPORT
        // GET /api/reports/tenant/{tenantId}/optimization
        //
        // Full per-user table — every user with a recommendation row.
        // Includes activity profile, feature requirements summary, and saving detail.
        // Supports filtering and pagination.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("{tenantId:guid}/optimization")]
        [ProducesResponseType(typeof(UserOptimizationReport), StatusCodes.Status200OK)]
        public async Task<ActionResult<UserOptimizationReport>> GetOptimizationReport(
            Guid tenantId,
            [FromQuery] string? status = null,   // Pending|Approved|Applied|Dismissed
            [FromQuery] string? type = null,   // Downgrade|Remove|InactiveUser|AlreadyOptimal|NoChange
            [FromQuery] decimal minSaving = 0m,
            [FromQuery] string? activityStatus = null, // Active|Idle|LongIdle|Inactive
            [FromQuery] int page = 1,
            [FromQuery] int limit = 100)
        {
            if (page < 1 || limit is < 1 or > 500)
                return BadRequest(new ReportError("page >= 1 and limit between 1–500."));

            // ── Load recommendations with TenantUser navigation ──────────────────
            // ActivityProfile is .Ignore()'d on UserLicenseRecommendation — load separately.
            var query = _context.UserLicenseRecommendations
                .Include(r => r.TenantUser)
                .Where(r => r.TenantId == tenantId);

            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(r => r.Status == status);

            if (!string.IsNullOrWhiteSpace(type))
                query = query.Where(r => r.RecommendationType == type);

            if (minSaving > 0)
                query = query.Where(r => r.MonthlySaving >= minSaving);

            // activityStatus filter applied in memory after joining activity profiles
            var total = await query.CountAsync();

            // Aggregate totals across the full filtered set (not just the page)
            // Pull minimal columns to memory for aggregation — EF cannot translate
            // conditional expressions or null-coalescing chains inside GroupBy.Sum().
            var aggRaw = await query
                .Select(r => new
                {
                    r.RecommendationType,
                    CurrentMonthlyCost = r.CurrentMonthlyCost ?? 0m,
                    RecommendedMonthlyCost = r.RecommendedMonthlyCost,
                    MonthlySaving = r.MonthlySaving,
                })
                .ToListAsync();

            var aggSet = new
            {
                TotalCurrentCost = aggRaw.Sum(r => r.CurrentMonthlyCost),
                TotalOptimisedCost = aggRaw.Sum(r =>
                    r.RecommendationType == "Remove" ? 0m :
                    r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost),
                TotalSaving = aggRaw
                    .Where(r => r.RecommendationType is not "NoChange" and not "AlreadyOptimal")
                    .Sum(r => r.MonthlySaving),
            };

            // ── Load all activity profiles for the tenant (used for filter + rows) ─
            var activityProfiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToDictionaryAsync(p => p.TenantUserId);

            // Apply activityStatus filter in memory using the separately loaded profiles
            var allRecs = await query
                .OrderByDescending(r => r.MonthlySaving)
                .ThenBy(r => r.TenantUser!.DisplayName)
                .ToListAsync();

            if (!string.IsNullOrWhiteSpace(activityStatus))
            {
                allRecs = allRecs
                    .Where(r => activityProfiles.TryGetValue(r.TenantUserId, out var ap)
                                && ap.ActivityStatus == activityStatus)
                    .ToList();
            }

            var filteredTotal = allRecs.Count;

            // ── Page in memory ────────────────────────────────────────────────────
            var pagedRecs = allRecs
                .Skip((page - 1) * limit)
                .Take(limit)
                .ToList();

            var userIds = pagedRecs.Select(r => r.TenantUserId).ToList();
            var featureReqs = await _context.UserFeatureRequirements
                .Where(f => userIds.Contains(f.TenantUserId))
                .ToDictionaryAsync(f => f.TenantUserId);

            // ── Map to rows ───────────────────────────────────────────────────────
            var rows = pagedRecs.Select(r =>
            {
                activityProfiles.TryGetValue(r.TenantUserId, out var ap);
                featureReqs.TryGetValue(r.TenantUserId, out var fr);
                var isNoSave = r.RecommendationType is "NoChange" or "AlreadyOptimal";

                return new UserOptimizationRow(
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

            // ── Summary counts for the filtered set ───────────────────────────────
            var filterSummary = new OptimizationReportSummary(
                TotalUsers: filteredTotal,
                UsersWithSavings: pagedRecs.Count(r =>
                    r.RecommendationType is not "NoChange" and not "AlreadyOptimal"
                    && r.MonthlySaving > 0),
                DowngradeCount: pagedRecs.Count(r => r.RecommendationType == "Downgrade"),
                RemoveCount: pagedRecs.Count(r => r.RecommendationType == "Remove"),
                InactiveCount: pagedRecs.Count(r => r.RecommendationType == "InactiveUser"),
                AlreadyOptimalCount: pagedRecs.Count(r => r.RecommendationType == "AlreadyOptimal"),
                NoChangeCount: pagedRecs.Count(r => r.RecommendationType == "NoChange"),
                PendingCount: pagedRecs.Count(r => r.Status == "Pending"),
                ApprovedCount: pagedRecs.Count(r => r.Status == "Approved"),
                AppliedCount: pagedRecs.Count(r => r.Status == "Applied"),
                DismissedCount: pagedRecs.Count(r => r.Status == "Dismissed"),
                TotalCurrentCost: Math.Round(aggSet.TotalCurrentCost, 2),
                TotalOptimisedCost: Math.Round(aggSet.TotalOptimisedCost, 2),
                TotalMonthlySaving: Math.Round(aggSet.TotalSaving, 2),
                TotalAnnualSaving: Math.Round(aggSet.TotalSaving * 12, 2)
            );

            _logger.LogInformation(
                "OptimizationReport — tenant {TenantId}: {Total} rows, " +
                "filter status={Status} type={Type} minSaving={Min}",
                tenantId, total, status ?? "all", type ?? "all", minSaving);

            return Ok(new UserOptimizationReport(
                TenantId: tenantId,
                ReportGeneratedAt: DateTimeOffset.UtcNow,
                Summary: filterSummary,
                Rows: rows,
                Total: filteredTotal,
                Page: page,
                Limit: limit,
                Pages: (int)Math.Ceiling((double)filteredTotal / limit)
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 3. LICENCE USAGE REPORT
        // GET /api/reports/tenant/{tenantId}/licenses
        //
        // Returns:
        //   • Per-SKU: purchased, assigned, available, suspended, unit price,
        //     monthly spend, wasted cost (purchased but unassigned)
        //   • Exchange plan distribution (Kiosk / Plan1 / Plan2)
        //   • User-type split (E-tier vs F-tier vs Unlicensed)
        //   • Totals and utilisation %
        //   • Alerts: suspended SKUs, over-assigned, under-utilised (< 70% used)
        //   • Per-user licence detail (paginated, ?page=&limit=)
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewLicenses")]
        [HttpGet("{tenantId:guid}/licenses")]
        [ProducesResponseType(typeof(LicenseUsageReport), StatusCodes.Status200OK)]
        public async Task<ActionResult<LicenseUsageReport>> GetLicenseUsageReport(
            Guid tenantId,
            [FromQuery] Guid resellerId,
            [FromQuery] string currencyCode = "EUR",
            [FromQuery] int page = 1,
            [FromQuery] int limit = 100)
        {
            if (page < 1 || limit is < 1 or > 500)
                return BadRequest(new ReportError("page >= 1 and limit between 1–500."));

            currencyCode = SanitiseCurrency(currencyCode);

            // ── Licence overviews (subscribedSkus) ────────────────────────────────
            var skuOverviews = await _context.TenantLicenseOverviews
                .Where(s => s.TenantId == tenantId)
                .OrderBy(s => s.ProductName)
                .ToListAsync();

            // ── Resolve effective price per SKU ───────────────────────────────────
            var skuRows = new List<LicenseSkuRow>();
            foreach (var sku in skuOverviews)
            {
                var price = await _pricing.GetEffectivePriceAsync(
                    tenantId, resellerId, sku.SkuId, "EU", currencyCode);

                var unitPrice = price?.EffectivePrice ?? 0m;
                var assignedCost = Math.Round(unitPrice * sku.AssignedUnits, 2);
                var purchasedCost = Math.Round(unitPrice * sku.PurchasedUnits, 2);
                var wastedCost = Math.Round(unitPrice * sku.AvailableUnits, 2); // purchased but unused

                var utilPct = sku.PurchasedUnits > 0
                    ? Math.Round((decimal)sku.AssignedUnits / sku.PurchasedUnits * 100, 1)
                    : 0m;

                skuRows.Add(new LicenseSkuRow(
                    SkuId: sku.SkuId,
                    SkuPartNumber: sku.SkuPartNumber,
                    ProductName: sku.ProductName ?? sku.SkuPartNumber,
                    PurchasedUnits: sku.PurchasedUnits,
                    AssignedUnits: sku.AssignedUnits,
                    AvailableUnits: sku.AvailableUnits,
                    SuspendedUnits: sku.SuspendedUnits,
                    WarningUnits: sku.WarningUnits,
                    CapabilityStatus: sku.CapabilityStatus ?? "Enabled",
                    UnitPrice: Math.Round(unitPrice, 4),
                    AssignedMonthlyCost: assignedCost,
                    AssignedAnnualCost: Math.Round(assignedCost * 12, 2),
                    PurchasedMonthlyCost: purchasedCost,
                    WastedMonthlyCost: wastedCost,
                    WastedAnnualCost: Math.Round(wastedCost * 12, 2),
                    UtilisationPercent: utilPct,
                    CurrencyCode: currencyCode,
                    PriceSourceLevel: price?.PriceSourceLevel,
                    SyncedAt: sku.SyncedAt
                ));
            }

            // ── Totals ────────────────────────────────────────────────────────────
            var totals = new LicenseTotals(
                TotalSkus: skuRows.Count,
                TotalPurchased: skuRows.Sum(s => s.PurchasedUnits),
                TotalAssigned: skuRows.Sum(s => s.AssignedUnits),
                TotalAvailable: skuRows.Sum(s => s.AvailableUnits),
                TotalSuspended: skuRows.Sum(s => s.SuspendedUnits),
                OverallUtilisationPct: skuRows.Sum(s => s.PurchasedUnits) > 0
                    ? Math.Round((decimal)skuRows.Sum(s => s.AssignedUnits)
                        / skuRows.Sum(s => s.PurchasedUnits) * 100, 1)
                    : 0m,
                TotalMonthlySpend: Math.Round(skuRows.Sum(s => s.AssignedMonthlyCost), 2),
                TotalAnnualSpend: Math.Round(skuRows.Sum(s => s.AssignedAnnualCost), 2),
                TotalWastedMonthly: Math.Round(skuRows.Sum(s => s.WastedMonthlyCost), 2),
                TotalWastedAnnual: Math.Round(skuRows.Sum(s => s.WastedAnnualCost), 2),
                CurrencyCode: currencyCode
            );

            // ── Alerts ────────────────────────────────────────────────────────────
            var alerts = new LicenseAlerts(
                SuspendedSkus: skuRows.Where(s => s.CapabilityStatus == "Suspended")
                                         .Select(s => new SkuAlert(s.SkuPartNumber, s.ProductName,
                                             s.CapabilityStatus, s.SuspendedUnits))
                                         .ToList(),
                WarningSkus: skuRows.Where(s => s.WarningUnits > 0 || s.CapabilityStatus == "Warning")
                                         .Select(s => new SkuAlert(s.SkuPartNumber, s.ProductName,
                                             s.CapabilityStatus, s.WarningUnits))
                                         .ToList(),
                OverAssignedSkus: skuRows.Where(s => s.AvailableUnits < 0)
                                         .Select(s => new SkuAlert(s.SkuPartNumber, s.ProductName,
                                             "OverAssigned", Math.Abs(s.AvailableUnits)))
                                         .ToList(),
                UnderUsedSkus: skuRows.Where(s => s.UtilisationPercent < 70 && s.PurchasedUnits >= 5)
                                         .OrderBy(s => s.UtilisationPercent)
                                         .Select(s => new SkuAlert(s.SkuPartNumber, s.ProductName,
                                             $"{s.UtilisationPercent}% utilised", s.AvailableUnits))
                                         .ToList()
            );

            // ── Exchange plan distribution ────────────────────────────────────────
            var mailboxes = await _context.UserMailboxUsages
                .Where(m => m.TenantId == tenantId)
                .ToListAsync();

            var exchangeDist = new ExchangePlanDistribution(
                KioskCount: mailboxes.Count(m => m.RequiredExchangePlan == "Kiosk"),
                Plan1Count: mailboxes.Count(m => m.RequiredExchangePlan == "Plan1"),
                Plan2Count: mailboxes.Count(m => m.RequiredExchangePlan == "Plan2"),
                TotalMailboxes: mailboxes.Count,
                TotalMailboxGb: Math.Round(mailboxes.Sum(m => m.MailboxSizeGb ?? 0m), 2),
                AvgMailboxGb: mailboxes.Count > 0
                    ? Math.Round(mailboxes.Average(m => m.MailboxSizeGb ?? 0m), 2)
                    : 0m
            );

            // ── User licence type split ───────────────────────────────────────────
            var assignments = await _context.UserLicenseAssignments
                .Where(a => a.TenantId == tenantId)
                .ToListAsync();

            // StringComparer overload is not supported by EF — pull to list first
            var catalogBySkuId = (await _context.LicenseComponentMaps
                .ToListAsync())
                .ToDictionary(l => l.SkuId, StringComparer.OrdinalIgnoreCase);

            var totalActive = await _context.TenantUsers
                .CountAsync(u => u.TenantId == tenantId && u.AccountEnabled);

            var licensedUserIds = assignments
                .Select(a => a.TenantUserId).Distinct().ToHashSet();

            var userTypeSplit = new UserTypeSplit(
                ETierCount: licensedUserIds.Count(uid =>
                    assignments.Where(a => a.TenantUserId == uid)
                        .Any(a => catalogBySkuId.TryGetValue(a.SkuId, out var lc) && lc.UserType != "F")),
                FTierCount: licensedUserIds.Count(uid =>
                    assignments.Where(a => a.TenantUserId == uid)
                        .All(a => !catalogBySkuId.TryGetValue(a.SkuId, out var lc) || lc.UserType == "F")),
                UnlicensedCount: Math.Max(0, totalActive - licensedUserIds.Count),
                TotalActiveUsers: totalActive
            );

            // ── Per-user licence detail (paginated) ───────────────────────────────
            var userTotal = await _context.TenantUsers
                .CountAsync(u => u.TenantId == tenantId);

            // Pull to memory first — EF cannot translate named-argument record
            // constructors or nested .Select() projections to SQL expression trees.
            var rawUsers = await _context.TenantUsers
                .Include(u => u.LicenseAssignments)
                .Where(u => u.TenantId == tenantId)
                .OrderBy(u => u.DisplayName)
                .Skip((page - 1) * limit)
                .Take(limit)
                .ToListAsync();

            var userDetails = rawUsers.Select(u => new UserLicenseDetail(
                TenantUserId: u.Id,
                DisplayName: u.DisplayName,
                UserPrincipalName: u.UserPrincipalName,
                AccountEnabled: u.AccountEnabled,
                Licenses: u.LicenseAssignments
                    .Select(a => new AssignedLicense(
                        SkuId: a.SkuId,
                        SkuPartNumber: a.SkuPartNumber,
                        ProductName: a.ProductName ?? a.SkuPartNumber,
                        AssignmentStatus: a.AssignmentStatus ?? "Active"))
                    .ToList()
            )).ToList();

            _logger.LogInformation(
                "LicenseUsageReport — tenant {TenantId}: {SkuCount} SKUs, " +
                "spend={Spend:F2}, wasted={Wasted:F2} {Currency}",
                tenantId, skuRows.Count, totals.TotalMonthlySpend,
                totals.TotalWastedMonthly, currencyCode);

            return Ok(new LicenseUsageReport(
                TenantId: tenantId,
                CurrencyCode: currencyCode,
                ReportGeneratedAt: DateTimeOffset.UtcNow,

                // SKU inventory
                Licences: skuRows,
                Totals: totals,
                Alerts: alerts,

                // Distribution analysis
                ExchangePlans: exchangeDist,
                UserTypeSplit: userTypeSplit,

                // Per-user detail
                UserDetails: userDetails,
                UserTotal: userTotal,
                UserPage: page,
                UserLimit: limit,
                UserPages: (int)Math.Ceiling((double)userTotal / limit)
            ));
        }

        // ── Helpers ───────────────────────────────────────────────────────────────

        private static string SanitiseCurrency(string code)
        {
            var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "EUR","USD","GBP","SEK","DKK","NOK","PLN","CZK","HUF","RON","BGN" };
            return valid.Contains(code) ? code.ToUpperInvariant() : "EUR";
        }

        private static decimal RoundSum(List<UserLicenseRecommendation> recs, string type)
            => Math.Round(recs.Where(r => r.RecommendationType == type).Sum(r => r.MonthlySaving), 2);

        private static int CountType(List<UserLicenseRecommendation> recs, string type)
            => recs.Count(r => r.RecommendationType == type);
    }
}
