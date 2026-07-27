using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Controllers
{
    // ══════════════════════════════════════════════════════════════════════════════
    // DASHBOARD CONTROLLER
    //
    // Three dashboard endpoints — each aggregates data from the shared DB
    // (ImportService writes, LicenseService reads via ExcludeFromMigrations views).
    //
    // Financial Dashboard  → current spend, optimised spend, savings potential
    // Technical Dashboard  → users, activity status, licences, usage metrics
    // Contracts Dashboard  → purchased, assigned, available licences per SKU
    // ══════════════════════════════════════════════════════════════════════════════

    [ApiController]
    [Route("api/dashboard")]
    [Authorize]
    public class DashboardController : ControllerBase
    {
        private readonly LicenseDbContext _context;
        private readonly IPricingService _pricing;
        private readonly ILogger<DashboardController> _logger;

        public DashboardController(
            LicenseDbContext context,
            IPricingService pricing,
            ILogger<DashboardController> logger)
        {
            _context = context;
            _pricing = pricing;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // FINANCIAL DASHBOARD
        // GET /api/dashboard/financial/{tenantId}
        //
        // Displays:
        //   • Current monthly + annual software spend
        //   • Optimised spend (after applying all Approved/Pending recommendations)
        //   • Savings potential (monthly + annual + percentage)
        //   • Breakdown by recommendation type (Downgrade, Remove, Inactive)
        //   • Top 10 users with highest savings potential
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("financial/{tenantId:guid}")]
        [ProducesResponseType(typeof(FinancialDashboard), StatusCodes.Status200OK)]
        public async Task<ActionResult<FinancialDashboard>> GetFinancialDashboard(
            Guid tenantId,
            [FromQuery] Guid? resellerId = null,
            [FromQuery] string currencyCode = "EUR")
        {
            currencyCode = SanitiseCurrency(currencyCode);

            // ── Optimisation summary (from last engine run) ───────────────────────
            var summary = await _context.TenantOptimizationSummaries
                .FirstOrDefaultAsync(s => s.TenantId == tenantId);

            // ── Per-user recommendations with DisplayName ────────────────────────
            var recommendations = await _context.UserLicenseRecommendations
                .Include(r => r.TenantUser)
                .Where(r => r.TenantId == tenantId)
                .ToListAsync();

            var pending = recommendations.Where(r => r.Status == "Pending").ToList();
            var approved = recommendations.Where(r => r.Status == "Approved").ToList();
            var dismissed = recommendations.Where(r => r.Status == "Dismissed").ToList();
            var applied = recommendations.Where(r => r.Status == "Applied").ToList();

            // Actionable = Pending + Approved (exclude Already Optimal, NoChange, Dismissed)
            var actionable = recommendations
                .Where(r => r.Status is "Pending" or "Approved"
                         && r.RecommendationType is "Downgrade" or "Remove" or "InactiveUser")
                .ToList();

            var currentMonthlySpend = summary?.CurrentMonthlySpend ?? 0m;
            var totalMonthlySaving = summary?.TotalMonthlySaving ?? 0m;
            var totalAnnualSaving = summary?.TotalAnnualSaving ?? 0m;
            var savingPercent = summary?.SavingPercent ?? 0m;
            var optimisedMonthlySpend = currentMonthlySpend - totalMonthlySaving;

            // ── Breakdown by recommendation type ──────────────────────────────────
            var downgradeSaving = actionable
                .Where(r => r.RecommendationType == "Downgrade")
                .Sum(r => r.MonthlySaving);

            var removeSaving = actionable
                .Where(r => r.RecommendationType == "Remove")
                .Sum(r => r.MonthlySaving);

            var inactiveSaving = actionable
                .Where(r => r.RecommendationType == "InactiveUser")
                .Sum(r => r.MonthlySaving);

            // ── Top 10 users by savings potential ────────────────────────────────
            var topSavers = actionable
                .OrderByDescending(r => r.MonthlySaving)
                .Take(10)
                .Select(r => new TopSaverItem(
                    UserId: r.TenantUserId,
                    DisplayName: r.TenantUser?.DisplayName ?? r.UserPrincipalName ?? "—",
                    UserPrincipalName: r.UserPrincipalName,
                    CurrentProduct: r.CurrentProductName,
                    RecommendedProduct: r.RecommendedProductName,
                    CurrentMonthlyCost: r.CurrentMonthlyCost ?? 0m,
                    RecommendedMonthlyCost: r.RecommendedMonthlyCost ?? 0m,
                    MonthlySaving: r.MonthlySaving,
                    AnnualSaving: r.AnnualSaving,
                    RecommendationType: r.RecommendationType
                ))
                .ToList();

            _logger.LogInformation(
                "Financial dashboard — tenant {TenantId}: spend {Spend:F2}, saving {Saving:F2} {Currency}",
                tenantId, currentMonthlySpend, totalMonthlySaving, currencyCode);

            var roundedCurrentSpend = Math.Round(currentMonthlySpend, 2);
            var roundedOptimisedSpend = Math.Round(optimisedMonthlySpend, 2);
            var roundedSavings = Math.Round(totalMonthlySaving, 2);

            return Ok(new FinancialDashboard(
                TenantId: tenantId,
                CurrencyCode: currencyCode,

                // ── Three headline KPI cards ──────────────────────────────────────
                TotalSpend: roundedCurrentSpend,     // e.g. 18000.00
                Optimized: roundedOptimisedSpend,   // e.g. 14500.00
                Savings: roundedSavings,          // e.g.  3500.00

                // ── Monthly detail ────────────────────────────────────────────────
                CurrentMonthlySpend: roundedCurrentSpend,
                CurrentAnnualSpend: Math.Round(currentMonthlySpend * 12, 2),
                OptimisedMonthlySpend: roundedOptimisedSpend,
                OptimisedAnnualSpend: Math.Round(optimisedMonthlySpend * 12, 2),
                PotentialMonthlySaving: roundedSavings,
                PotentialAnnualSaving: Math.Round(totalAnnualSaving, 2),
                SavingPercent: Math.Round(savingPercent, 1),

                BreakdownByType: new SavingBreakdown(
                    DowngradeSaving: Math.Round(downgradeSaving, 2),
                    RemoveSaving: Math.Round(removeSaving, 2),
                    InactiveSaving: Math.Round(inactiveSaving, 2)
                ),
                RecommendationCounts: new RecommendationCounts(
                    Pending: pending.Count,
                    Approved: approved.Count,
                    Applied: applied.Count,
                    Dismissed: dismissed.Count
                ),
                TopSavers: topSavers,
                LastComputedAt: summary?.ComputedAt
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // TECHNICAL DASHBOARD
        // GET /api/dashboard/technical/{tenantId}
        //
        // Displays:
        //   • Total / Active / Disabled users
        //   • Active / Idle / Inactive breakdown (from activity profiles)
        //   • Licensed vs unlicensed users
        //   • Mailbox size distribution (Kiosk / Plan1 / Plan2)
        //   • Teams engagement metrics
        //   • OneDrive storage summary
        //   • M365 app usage (desktop vs web vs mobile)
        //   • Last sync timestamp
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("technical/{tenantId:guid}")]
        [ProducesResponseType(typeof(TechnicalDashboard), StatusCodes.Status200OK)]
        public async Task<ActionResult<TechnicalDashboard>> GetTechnicalDashboard(Guid tenantId)
        {
            // ── Users ─────────────────────────────────────────────────────────────
            var users = await _context.TenantUsers
                .Where(u => u.TenantId == tenantId)
                .ToListAsync();

            var totalUsers = users.Count;
            var activeUsers = users.Count(u => u.AccountEnabled);
            var disabledUsers = users.Count(u => !u.AccountEnabled);

            // ── Activity profiles (Step 1 output from optimisation engine) ────────
            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToListAsync();

            var profilesRun = profiles.Count > 0;
            // Active  = Active + New (newly onboarded, no prior data yet)
            var activeM365 = profiles.Count(p =>
                p.ActivityStatus == "Active" || p.ActivityStatus == "New");
            var idleM365 = profiles.Count(p => p.ActivityStatus == "Idle");
            var longIdleM365 = profiles.Count(p => p.ActivityStatus == "LongIdle");
            // Inactive = Inactive + Blocked
            var inactiveM365 = profiles.Count(p =>
                p.ActivityStatus == "Inactive" || p.ActivityStatus == "Blocked");

            // Product usage flags
            var usesExchange = profiles.Count(p => p.UsesExchange);
            var usesTeams = profiles.Count(p => p.UsesTeams);
            var usesOneDrive = profiles.Count(p => p.UsesOneDrive);
            var usesSharePoint = profiles.Count(p => p.UsesSharePoint);
            var usesDesktop = profiles.Count(p => p.UsesLocalOffice);

            // ── Licences ──────────────────────────────────────────────────────────
            var licensedUsers = await _context.UserLicenseAssignments
                .Where(l => l.TenantId == tenantId)
                .Select(l => l.TenantUserId)
                .Distinct()
                .CountAsync();

            var unlicensedUsers = Math.Max(0, activeUsers - licensedUsers);

            // ── Mailbox ───────────────────────────────────────────────────────────
            var mailboxes = await _context.UserMailboxUsages
                .Where(m => m.TenantId == tenantId)
                .ToListAsync();

            var totalMailboxGb = mailboxes.Sum(m => m.MailboxSizeGb ?? 0m);
            var avgMailboxGb = mailboxes.Count > 0
                ? totalMailboxGb / mailboxes.Count : 0m;

            // Exchange plan distribution (uses resolved thresholds from optimization_settings)
            var kioskCount = mailboxes.Count(m => m.RequiredExchangePlan == "Kiosk");
            var plan1Count = mailboxes.Count(m => m.RequiredExchangePlan == "Plan1");
            var plan2Count = mailboxes.Count(m => m.RequiredExchangePlan == "Plan2");

            // ── Teams ─────────────────────────────────────────────────────────────
            var teams = await _context.UserTeamsActivities
                .Where(t => t.TenantId == tenantId)
                .ToListAsync();

            var teamsLicensed = teams.Count(t => t.IsLicensed);
            var teamsActive30d = teams.Count(t =>
                t.LastActivityDate.HasValue &&
                t.LastActivityDate >= DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)));
            var totalMessages = teams.Sum(t => (t.TeamChatMessageCount ?? 0) + (t.PrivateChatMessageCount ?? 0));
            var totalCalls = teams.Sum(t => t.CallCount ?? 0);
            var totalMeetings = teams.Sum(t => t.MeetingCount ?? 0);

            // ── OneDrive ──────────────────────────────────────────────────────────
            var onedrive = await _context.UserOneDriveUsages
                .Where(o => o.TenantId == tenantId)
                .ToListAsync();

            var totalOneDriveGb = onedrive.Sum(o => o.StorageUsedGb ?? 0m);
            var totalAllocatedGb = onedrive.Sum(o => o.StorageAllocatedGb ?? 0m);
            var storageUtilisation = totalAllocatedGb > 0
                ? Math.Round(totalOneDriveGb / totalAllocatedGb * 100, 1) : 0m;

            // ── M365 App usage ────────────────────────────────────────────────────
            var appDetails = await _context.UserM365AppDetails
                .Where(a => a.TenantId == tenantId)
                .ToListAsync();

            var desktopOfficeUsers = appDetails.Count(a => a.UsesLocalOffice);
            var webOfficeUsers = appDetails.Count(a =>
                a.WordWeb || a.ExcelWeb || a.PowerPointWeb);
            var mobileOfficeUsers = appDetails.Count(a =>
                a.WordMobile || a.ExcelMobile || a.PowerPointMobile);
            var teamsWebUsers = appDetails.Count(a => a.TeamsWeb);
            var teamsMobileUsers = appDetails.Count(a => a.TeamsMobile);

            // ── Last sync ─────────────────────────────────────────────────────────
            var lastSyncedAt = users.Count > 0
                ? users.Max(u => (DateTimeOffset?)u.SyncedAt)
                : null;

            return Ok(new TechnicalDashboard(
                TenantId: tenantId,
                LastSyncedAt: lastSyncedAt,

                // Users
                Users: new UserStats(
                    Total: totalUsers,
                    Active: activeUsers,
                    Disabled: disabledUsers,
                    Licensed: licensedUsers,
                    Unlicensed: unlicensedUsers
                ),

                // M365 Activity (from optimisation profiles — null if engine hasn't run)
                // Active  = Active + New
                // Inactive = Inactive + Blocked
                Activity: profilesRun ? new ActivityStats(
                    Active: activeM365,
                    Idle: idleM365,
                    LongIdle: longIdleM365,
                    Inactive: inactiveM365,
                    ActivePercent: totalUsers > 0 ? Math.Round((decimal)activeM365 / totalUsers * 100, 1) : 0,
                    IdlePercent: totalUsers > 0 ? Math.Round((decimal)idleM365 / totalUsers * 100, 1) : 0,
                    LongIdlePercent: totalUsers > 0 ? Math.Round((decimal)longIdleM365 / totalUsers * 100, 1) : 0,
                    InactivePercent: totalUsers > 0 ? Math.Round((decimal)inactiveM365 / totalUsers * 100, 1) : 0
                ) : null,

                // Product usage
                ProductUsage: new ProductUsageStats(
                    UsersWithExchange: usesExchange,
                    UsersWithTeams: usesTeams,
                    UsersWithOneDrive: usesOneDrive,
                    UsersWithSharePoint: usesSharePoint,
                    UsersWithDesktopOffice: usesDesktop
                ),

                // Mailbox
                Mailbox: new MailboxStats(
                    TotalMailboxes: mailboxes.Count,
                    TotalSizeGb: Math.Round(totalMailboxGb, 2),
                    AverageSizeGb: Math.Round(avgMailboxGb, 2),
                    KioskPlanCount: kioskCount,
                    Plan1Count: plan1Count,
                    Plan2Count: plan2Count
                ),

                // Teams
                Teams: new TeamsStats(
                    LicensedUsers: teamsLicensed,
                    ActiveLast30Days: teamsActive30d,
                    TotalMessages: totalMessages,
                    TotalCalls: totalCalls,
                    TotalMeetings: totalMeetings,
                    WebUsers: teamsWebUsers,
                    MobileUsers: teamsMobileUsers
                ),

                // OneDrive
                OneDrive: new OneDriveStats(
                    TotalUsers: onedrive.Count,
                    TotalUsedGb: Math.Round(totalOneDriveGb, 2),
                    TotalAllocatedGb: Math.Round(totalAllocatedGb, 2),
                    StorageUtilisationPercent: storageUtilisation
                ),

                // M365 App platform usage
                AppUsage: new AppUsageStats(
                    DesktopOfficeUsers: desktopOfficeUsers,
                    WebOfficeUsers: webOfficeUsers,
                    MobileOfficeUsers: mobileOfficeUsers
                )
            ));
        }


        // ══════════════════════════════════════════════════════════════════════════
        // TENANT DASHBOARD  (single-call — all data + chart series)
        // GET /api/dashboard/tenant/{tenantId}
        //
        // Returns:
        //  • KPI cards  — Total Users, Active, Idle, Inactive,
        //                 Assigned Licences, Current Spend, Optimised Spend, Savings
        //  • Charts
        //    - activityDistribution  → pie/donut  (Active / Idle / Inactive counts)
        //    - licenceUsage          → bar        (per-SKU purchased vs assigned)
        //    - savingsGraph          → bar        (top-10 users current vs optimised cost)
        //    - productUsage          → horizontal bar (Exchange/Teams/OneDrive/SharePoint)
        //    - spendComparison       → [Current Spend, Optimised Spend, Savings] for
        //                              the headline 3-bar chart
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("tenant/{tenantId:guid}")]
        [ProducesResponseType(typeof(TenantDashboard), StatusCodes.Status200OK)]
        public async Task<ActionResult<TenantDashboard>> GetTenantDashboard(
            Guid tenantId,
            [FromQuery] Guid resellerId,
            [FromQuery] string currencyCode = "EUR")
        {
            currencyCode = SanitiseCurrency(currencyCode);
            var now = DateTimeOffset.UtcNow;

            // ── 1. Users ──────────────────────────────────────────────────────────
            var users = await _context.TenantUsers
                .Where(u => u.TenantId == tenantId)
                .ToListAsync();

            var totalUsers = users.Count;
            var activeUsers = users.Count(u => u.AccountEnabled);

            // ── 2. Activity profiles ──────────────────────────────────────────────
            var profiles = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToListAsync();

            var profilesRun = profiles.Count > 0;
            // Active  = Active + New
            var activeM365 = profiles.Count(p =>
                p.ActivityStatus == "Active" || p.ActivityStatus == "New");
            var idleM365 = profiles.Count(p => p.ActivityStatus == "Idle");
            var longIdleM365 = profiles.Count(p => p.ActivityStatus == "LongIdle");
            // Inactive = Inactive + Blocked
            var inactiveM365 = profiles.Count(p =>
                p.ActivityStatus == "Inactive" || p.ActivityStatus == "Blocked");

            // ── 3. Licences ───────────────────────────────────────────────────────
            var assignedLicences = await _context.UserLicenseAssignments
                .Where(l => l.TenantId == tenantId)
                .Select(l => l.TenantUserId)
                .Distinct()
                .CountAsync();

            // ── 4. Spend & savings (from optimisation summary) ────────────────────
            var optSummary = await _context.TenantOptimizationSummaries
                .FirstOrDefaultAsync(s => s.TenantId == tenantId);

            var currentSpend = Math.Round(optSummary?.CurrentMonthlySpend ?? 0m, 2);
            var totalSaving = Math.Round(optSummary?.TotalMonthlySaving ?? 0m, 2);
            var optimisedSpend = Math.Round(currentSpend - totalSaving, 2);
            var savingPct = Math.Round(optSummary?.SavingPercent ?? 0m, 1);

            // ── 5. Recommendations (for savings graph + pending count) ─────────────
            var recommendations = await _context.UserLicenseRecommendations
                .Include(r => r.TenantUser)
                .Where(r => r.TenantId == tenantId &&
                            r.RecommendationType != "AlreadyOptimal" &&
                            r.RecommendationType != "NoChange")
                .OrderByDescending(r => r.MonthlySaving)
                .Take(10)
                .ToListAsync();

            var pendingCount = await _context.UserLicenseRecommendations
                .CountAsync(r => r.TenantId == tenantId && r.Status == "Pending");

            // ── 6. Licence overview (per-SKU counts for licence-usage bar chart) ───
            var skuOverview = await _context.TenantLicenseOverviews
                .Where(s => s.TenantId == tenantId)
                .OrderByDescending(s => s.AssignedUnits)
                .Take(8)   // top 8 SKUs by usage
                .ToListAsync();

            // ── 7. Product usage counts ───────────────────────────────────────────
            var usesExchange = profiles.Count(p => p.UsesExchange);
            var usesTeams = profiles.Count(p => p.UsesTeams);
            var usesOneDrive = profiles.Count(p => p.UsesOneDrive);
            var usesSharePoint = profiles.Count(p => p.UsesSharePoint);
            var usesOffice = profiles.Count(p => p.UsesLocalOffice);

            // ── Last sync ─────────────────────────────────────────────────────────
            var lastSyncedAt = users.Count > 0
                ? users.Max(u => (DateTimeOffset?)u.SyncedAt) : null;

            _logger.LogInformation(
                "TenantDashboard — tenant {TenantId}, users={U}, " +
                "spend={Spend:F2}, saving={Saving:F2} {Cur}",
                tenantId, totalUsers, currentSpend, totalSaving, currencyCode);

            // ══════════════════════════════════════════════════════════════════════
            // BUILD RESPONSE
            // ══════════════════════════════════════════════════════════════════════
            return Ok(new TenantDashboard(

                // ── KPI Cards ─────────────────────────────────────────────────────
                KPIs: new TenantKPIs(
                    TotalUsers: totalUsers,
                    ActiveUsers: activeM365 > 0 ? activeM365 : activeUsers,
                    IdleUsers: idleM365,
                    LongIdleUsers: longIdleM365,
                    InactiveUsers: inactiveM365,
                    AssignedLicences: assignedLicences,
                    CurrentSpend: currentSpend,
                    OptimisedSpend: optimisedSpend,
                    SavingsPotential: totalSaving,
                    SavingPercent: savingPct,
                    PendingRecommendations: pendingCount,
                    CurrencyCode: currencyCode,
                    LastSyncedAt: lastSyncedAt,
                    OptimisationRunAt: optSummary?.ComputedAt
                ),

                // ── Chart 1: Activity Distribution (pie / donut) ──────────────────
                // Label | Value | Percent
                // Active = Active+New, Inactive = Inactive+Blocked
                ActivityDistribution: profilesRun
                    ? new ChartData(
                        Title: "User Activity Distribution",
                        Labels: ["Active", "Idle", "Long Idle", "Inactive"],
                        Series: [
                            new ChartSeries("Users",
                            [(decimal)activeM365, (decimal)idleM365,
                             (decimal)longIdleM365, (decimal)inactiveM365]),
                        ],
                        Annotations: [
                            $"Active: {(totalUsers > 0 ? Math.Round((decimal)activeM365/totalUsers*100,1) : 0)}%",
                        $"Idle: {(totalUsers > 0 ? Math.Round((decimal)idleM365/totalUsers*100,1) : 0)}%",
                        $"Long Idle: {(totalUsers > 0 ? Math.Round((decimal)longIdleM365/totalUsers*100,1) : 0)}%",
                        $"Inactive: {(totalUsers > 0 ? Math.Round((decimal)inactiveM365/totalUsers*100,1) : 0)}%",
                        ]
                    )
                    : null,

                // ── Chart 2: Licence Usage (grouped bar — purchased vs assigned) ───
                // One bar-group per SKU
                LicenceUsage: skuOverview.Count > 0
                    ? new ChartData(
                        Title: "Licence Usage by SKU",
                        Labels: skuOverview.Select(s => s.ProductName ?? s.SkuPartNumber).ToList(),
                        Series: [
                            new ChartSeries("Purchased", skuOverview.Select(s => (decimal)s.PurchasedUnits).ToList()),
                        new ChartSeries("Assigned",  skuOverview.Select(s => (decimal)s.AssignedUnits).ToList()),
                        new ChartSeries("Available", skuOverview.Select(s => (decimal)s.AvailableUnits).ToList()),
                        ],
                        Annotations: skuOverview
                            .Select(s => s.PurchasedUnits > 0
                                ? $"{Math.Round((decimal)s.AssignedUnits / s.PurchasedUnits * 100, 0)}% used"
                                : "0% used")
                            .ToList()
                    )
                    : null,

                // ── Chart 3: Savings Graph (horizontal bar — top 10 users) ─────────
                // Shows per-user Current vs Optimised cost, ordered by saving desc
                SavingsGraph: recommendations.Count > 0
                    ? new ChartData(
                        Title: "Top Savings Opportunities (per user / month)",
                        Labels: recommendations
                            .Select(r => r.TenantUser?.DisplayName ?? r.UserPrincipalName ?? "Unknown")
                            .ToList(),
                        Series: [
                            new ChartSeries("Current Cost",   recommendations.Select(r => Math.Round(r.CurrentMonthlyCost   ?? 0m, 2)).ToList()),
                        new ChartSeries("Optimised Cost", recommendations.Select(r => Math.Round(r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost ?? 0m, 2)).ToList()),
                        new ChartSeries("Saving",         recommendations.Select(r => Math.Round(r.MonthlySaving, 2)).ToList()),
                        ],
                        Annotations: recommendations
                            .Select(r => $"Save {currencyCode} {Math.Round(r.MonthlySaving, 2):F2}/mo")
                            .ToList()
                    )
                    : null,

                // ── Chart 4: Product Usage (horizontal bar) ────────────────────────
                // How many users actively use each product
                ProductUsage: profilesRun
                    ? new ChartData(
                        Title: "M365 Product Usage",
                        Labels: ["Exchange", "Teams", "OneDrive", "SharePoint", "Desktop Office"],
                        Series: [
                            new ChartSeries("Active Users",
                            [(decimal)usesExchange, (decimal)usesTeams,
                             (decimal)usesOneDrive, (decimal)usesSharePoint, (decimal)usesOffice])
                        ],
                        Annotations: [
                            $"{(totalUsers > 0 ? Math.Round((decimal)usesExchange/totalUsers*100,0) : 0)}%",
                        $"{(totalUsers > 0 ? Math.Round((decimal)usesTeams/totalUsers*100,0) : 0)}%",
                        $"{(totalUsers > 0 ? Math.Round((decimal)usesOneDrive/totalUsers*100,0) : 0)}%",
                        $"{(totalUsers > 0 ? Math.Round((decimal)usesSharePoint/totalUsers*100,0) : 0)}%",
                        $"{(totalUsers > 0 ? Math.Round((decimal)usesOffice/totalUsers*100,0) : 0)}%",
                        ]
                    )
                    : null,

                // ── Chart 5: Spend Comparison (3-bar headline chart) ───────────────
                // Current Spend | Optimised Spend | Savings Potential
                SpendComparison: new ChartData(
                    Title: $"Monthly Spend vs Savings ({currencyCode})",
                    Labels: ["Current Spend", "Optimised Spend", "Savings Potential"],
                    Series: [
                        new ChartSeries(currencyCode, [currentSpend, optimisedSpend, totalSaving])
                    ],
                    Annotations: [
                        $"{currencyCode} {currentSpend:F0}/mo",
                    $"{currencyCode} {optimisedSpend:F0}/mo",
                    $"{currencyCode} {totalSaving:F0}/mo saved ({savingPct}%)",
                    ]
                )
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // CONTRACTS DASHBOARD
        // GET /api/dashboard/contracts/{tenantId}
        //
        // Displays:
        //   • Per-SKU: purchased, assigned, available, suspended, warning units
        //   • Capability status (Enabled / Suspended / Warning)
        //   • Overall totals
        //   • Unassigned licences (cost waste)
        //   • SKUs approaching suspension (WarningUnits > 0)
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewLicenses")]
        [HttpGet("contracts/{tenantId:guid}")]
        [ProducesResponseType(typeof(ContractsDashboard), StatusCodes.Status200OK)]
        public async Task<ActionResult<ContractsDashboard>> GetContractsDashboard(
            Guid tenantId,
            [FromQuery] Guid resellerId,
            [FromQuery] string currencyCode = "EUR")
        {
            currencyCode = SanitiseCurrency(currencyCode);

            // ── Licence overview (from subscribedSkus sync) ───────────────────────
            var skus = await _context.TenantLicenseOverviews
                .Where(s => s.TenantId == tenantId)
                .OrderBy(s => s.SkuPartNumber)
                .ToListAsync();

            // ── Resolve effective price per SKU for cost calculation ──────────────
            var skuItems = new List<ContractSkuItem>();

            foreach (var sku in skus)
            {
                var price = await _pricing.GetEffectivePriceAsync(
                    tenantId, resellerId, sku.SkuId, "EU", currencyCode);

                var unitPrice = price?.EffectivePrice ?? 0m;
                var monthlyTotal = unitPrice * sku.AssignedUnits;
                var wastedCost = unitPrice * sku.AvailableUnits;  // unassigned but purchased

                skuItems.Add(new ContractSkuItem(
                    SkuId: sku.SkuId,
                    SkuPartNumber: sku.SkuPartNumber,
                    ProductName: sku.ProductName ?? sku.SkuPartNumber,
                    PurchasedUnits: sku.PurchasedUnits,
                    AssignedUnits: sku.AssignedUnits,
                    AvailableUnits: sku.AvailableUnits,
                    SuspendedUnits: sku.SuspendedUnits,
                    WarningUnits: sku.WarningUnits,
                    CapabilityStatus: sku.CapabilityStatus ?? "Enabled",
                    UnitPriceMonthly: Math.Round(unitPrice, 4),
                    MonthlySpend: Math.Round(monthlyTotal, 2),
                    AnnualSpend: Math.Round(monthlyTotal * 12, 2),
                    WastedMonthlyCost: Math.Round(wastedCost, 2),   // unassigned units cost
                    WastedAnnualCost: Math.Round(wastedCost * 12, 2),
                    CurrencyCode: currencyCode,
                    SyncedAt: sku.SyncedAt
                ));
            }

            // ── Totals ────────────────────────────────────────────────────────────
            var totalPurchased = skuItems.Sum(s => s.PurchasedUnits);
            var totalAssigned = skuItems.Sum(s => s.AssignedUnits);
            var totalAvailable = skuItems.Sum(s => s.AvailableUnits);
            var totalSuspended = skuItems.Sum(s => s.SuspendedUnits);

            var totalMonthlySpend = skuItems.Sum(s => s.MonthlySpend);
            var totalWastedMonthly = skuItems.Sum(s => s.WastedMonthlyCost);

            var utilisationPercent = totalPurchased > 0
                ? Math.Round((decimal)totalAssigned / totalPurchased * 100, 1) : 0m;

            // ── Alerts ────────────────────────────────────────────────────────────
            var suspendedSkus = skuItems.Where(s => s.CapabilityStatus == "Suspended").ToList();
            var warningSkus = skuItems.Where(s => s.WarningUnits > 0 || s.CapabilityStatus == "Warning").ToList();
            var overAssigned = skuItems.Where(s => s.AvailableUnits < 0).ToList();   // more assigned than purchased

            _logger.LogInformation(
                "Contracts dashboard — tenant {TenantId}: {Count} SKUs, {Purchased} purchased, " +
                "{Assigned} assigned, {Available} available",
                tenantId, skuItems.Count, totalPurchased, totalAssigned, totalAvailable);

            return Ok(new ContractsDashboard(
                TenantId: tenantId,
                CurrencyCode: currencyCode,

                // Per-SKU detail
                Licences: skuItems,

                // Totals
                Totals: new ContractTotals(
                    TotalSkus: skuItems.Count,
                    TotalPurchased: totalPurchased,
                    TotalAssigned: totalAssigned,
                    TotalAvailable: totalAvailable,
                    TotalSuspended: totalSuspended,
                    UtilisationPercent: utilisationPercent,
                    TotalMonthlySpend: Math.Round(totalMonthlySpend, 2),
                    TotalAnnualSpend: Math.Round(totalMonthlySpend * 12, 2),
                    WastedMonthlyCost: Math.Round(totalWastedMonthly, 2),
                    WastedAnnualCost: Math.Round(totalWastedMonthly * 12, 2)
                ),

                // Alerts
                Alerts: new ContractAlerts(
                    SuspendedSkus: suspendedSkus.Select(s => s.SkuPartNumber).ToList(),
                    WarningSkus: warningSkus.Select(s => s.SkuPartNumber).ToList(),
                    OverAssignedSkus: overAssigned.Select(s => s.SkuPartNumber).ToList()
                )
            ));
        }

        // ── Helpers ───────────────────────────────────────────────────────────────
        private static string SanitiseCurrency(string code)
        {
            var valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "EUR","USD","GBP","SEK","DKK","NOK","PLN","CZK","HUF","RON","BGN" };
            return valid.Contains(code) ? code.ToUpperInvariant() : "EUR";
        }
    }
}
