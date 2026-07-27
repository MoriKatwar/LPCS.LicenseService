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
    [ApiController]
    [Route("api/optimization")]
    public class OptimizationController : ControllerBase
    {
        private readonly IOptimizationOrchestrator _orchestrator;
        private readonly LicenseDbContext _context;
        private readonly ILogger<OptimizationController> _logger;

        public OptimizationController(
            IOptimizationOrchestrator orchestrator,
            LicenseDbContext context,
            ILogger<OptimizationController> logger)
        {
            _orchestrator = orchestrator;
            _context = context;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // POST /api/optimization/run
        // Trigger a full 5-step optimization run for a tenant.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanApplyOptimization")]
        [HttpPost("run")]
        [ProducesResponseType(typeof(OptimizationRunResult), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<OptimizationRunResult>> RunOptimization(
            [FromBody] RunOptimizationRequest request)
        {
            // ── Validate TenantId ─────────────────────────────────────────────────
            if (request.TenantId == Guid.Empty)
                return BadRequest(new ErrorResponse("TenantId is required and must not be empty."));

            if (request.ResellerId == Guid.Empty)
                return BadRequest(new ErrorResponse("ResellerId is required and must not be empty."));

            // ── Sanitise optional strings — reject Swagger placeholder values ─────
            var validCountryCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EU","US","GB","NL","DE","FR","BE","ES","IT","PL","SE","DK","NO","FI",
            "AT","CH","PT","IE","CZ","HU","RO","BG","HR","SK","SI","EE","LV","LT","LU","MT","CY"
        };

            var validCurrencyCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EUR","USD","GBP","SEK","DKK","NOK","PLN","CZK","HUF","RON","BGN","HRK"
        };

            var countryCode = !string.IsNullOrWhiteSpace(request.CountryCode)
                            && validCountryCodes.Contains(request.CountryCode)
                               ? request.CountryCode.ToUpperInvariant()
                               : "EU";

            var currencyCode = !string.IsNullOrWhiteSpace(request.CurrencyCode)
                            && validCurrencyCodes.Contains(request.CurrencyCode)
                               ? request.CurrencyCode.ToUpperInvariant()
                               : "EUR";

            _logger.LogInformation(
                "RunOptimization — TenantId: {TenantId}, ResellerId: {ResellerId}, " +
                "Country: {Country}, Currency: {Currency}",
                request.TenantId, request.ResellerId, countryCode, currencyCode);

            var result = await _orchestrator.RunAsync(
                request.TenantId,
                request.ResellerId,
                countryCode,
                currencyCode);

            return Ok(result);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/optimization/summary/{tenantId}
        // Get the latest optimization summary for a tenant.
        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/optimization/summary/{tenantId}
        //
        // Returns the top summary section for the optimization page:
        //   Total Current Cost  — what the tenant is paying now
        //   Total Optimized Cost — projected spend after all recommendations applied
        //   Total Savings        — CurrentCost − OptimizedCost
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("summary/{tenantId:guid}")]
        [ProducesResponseType(typeof(OptimizationSummaryResponse), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<ActionResult<OptimizationSummaryResponse>> GetSummary(Guid tenantId)
        {
            var summary = await _context.TenantOptimizationSummaries
                .FirstOrDefaultAsync(s => s.TenantId == tenantId);

            if (summary is null)
                return NotFound(new ErrorResponse(
                    "No optimization run found for this tenant. " +
                    "Call POST /api/optimization/run first."));

            var totalCurrentCost = Math.Round(summary.CurrentMonthlySpend, 2);
            var totalSavings = Math.Round(summary.TotalMonthlySaving, 2);
            var totalOptimisedCost = Math.Round(totalCurrentCost - totalSavings, 2);

            return Ok(new OptimizationSummaryResponse(
                TenantId: tenantId,
                TotalCurrentCost: totalCurrentCost,
                TotalOptimisedCost: totalOptimisedCost,
                TotalSavings: totalSavings,
                TotalCurrentCostAnnual: Math.Round(totalCurrentCost * 12, 2),
                TotalOptimisedCostAnnual: Math.Round(totalOptimisedCost * 12, 2),
                TotalSavingsAnnual: Math.Round(totalSavings * 12, 2),
                SavingPercent: Math.Round(summary.SavingPercent, 1),
                TotalUsersAnalyzed: summary.TotalUsersAnalyzed,
                UsersWithSavings: summary.UsersWithSavings,
                InactiveUsers: summary.InactiveUsers,
                DowngradeCandidates: summary.DowngradeCandidates,
                ComputedAt: summary.ComputedAt
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/optimization/recommendations/{tenantId}
        // List all user recommendations for a tenant.
        // ══════════════════════════════════════════════════════════════════════════
        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/optimization/recommendations/{tenantId}
        //
        // Returns the optimisation page response — includes per-user table rows
        // AND the summary section totals in one call.
        //
        // Filter shortcuts (for demo UI quick-filter buttons):
        //   ?filter=high-savings  → MonthlySaving > 20 (default threshold)
        //   ?filter=idle          → RecommendationType = InactiveUser, activityStatus = Idle
        //   ?filter=inactive      → RecommendationType = InactiveUser/Remove, status = Inactive
        //   (or use ?status= and ?type= for raw filters)
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpGet("recommendations/{tenantId:guid}")]
        [ProducesResponseType(typeof(OptimizationPageResponse), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
        public async Task<ActionResult<OptimizationPageResponse>> GetRecommendations(
            Guid tenantId,
            [FromQuery] string? filter = null,   // high-savings | idle | inactive
            [FromQuery] string? status = null,   // Pending | Approved | Applied | Dismissed
            [FromQuery] string? type = null,   // Downgrade | Remove | InactiveUser | AlreadyOptimal
            [FromQuery] decimal savingsMin = 0m,     // minimum monthly saving filter
            [FromQuery] int page = 1,
            [FromQuery] int limit = 100)
        {
            if (page < 1 || limit < 1 || limit > 500)
                return BadRequest(new ErrorResponse("page >= 1 and limit between 1–500."));

            var query = _context.UserLicenseRecommendations
                .Where(r => r.TenantId == tenantId);

            // ── platform_user: see only own recommendation ────────────────────────
            if (User.IsInRole("platform_user") &&
                !User.IsInRole("tenant_admin") && !User.IsInRole("tenant_viewer") &&
                !User.IsInRole("reseller_admin") && !User.IsInRole("super_admin"))
            {
                var upn = GetCallerUpn();
                if (string.IsNullOrWhiteSpace(upn)) return Forbid();
                query = query.Where(r => r.UserPrincipalName == upn);
            }

            // ── Quick-filter shortcuts (for demo filter buttons) ──────────────────
            if (!string.IsNullOrWhiteSpace(filter))
            {
                query = filter.ToLower() switch
                {
                    "high-savings" => query
                        .Where(r => r.MonthlySaving > 20m)
                        .Where(r => r.RecommendationType == "Downgrade" || r.RecommendationType == "Remove"),
                    "idle" => query
                        .Where(r => r.RecommendationType == "InactiveUser" || r.RecommendationType == "Downgrade"),
                    "inactive" => query
                        .Where(r => r.RecommendationType == "InactiveUser" || r.RecommendationType == "Remove"),
                    _ => query
                };
            }

            // ── Fine-grained filters ──────────────────────────────────────────────
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(r => r.Status == status);

            if (!string.IsNullOrWhiteSpace(type))
                query = query.Where(r => r.RecommendationType == type);

            if (savingsMin > 0)
                query = query.Where(r => r.MonthlySaving >= savingsMin);

            // ── Load all matching rows with TenantUser (for DisplayName) ─────────
            var allMatching = await query
                .Include(r => r.TenantUser)
                .OrderByDescending(r => r.MonthlySaving)
                .ToListAsync();

            // ── Summary totals (across the filtered set) ──────────────────────────
            var totalCurrentCost = allMatching.Sum(r => r.CurrentMonthlyCost ?? 0m);
            // For NoChange/AlreadyOptimal rows the optimised cost = current cost (saving = 0).
            // For Remove rows the optimised cost = 0.
            // For all others use the stored recommended cost.
            var totalOptimisedCost = allMatching.Sum(r =>
                r.RecommendationType == "Remove" ? 0m :
                r.RecommendationType is "NoChange" or "AlreadyOptimal"
                    ? (r.CurrentMonthlyCost ?? 0m)
                    : (r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost ?? 0m));
            var totalSaving = allMatching
                .Where(r => r.RecommendationType is not "NoChange" and not "AlreadyOptimal")
                .Sum(r => r.MonthlySaving);
            var savingPct = totalCurrentCost > 0
                ? Math.Round(totalSaving / totalCurrentCost * 100, 1) : 0m;

            // ── Paged table rows ──────────────────────────────────────────────────
            var pagedItems = allMatching
                .Skip((page - 1) * limit)
                .Take(limit)
                .Select(r => new OptimizationRow(
                    Id: r.Id,
                    DisplayName: r.TenantUser?.DisplayName ?? r.UserPrincipalName ?? "—",
                    UserName: r.UserPrincipalName ?? r.TenantUserId.ToString(),
                    CurrentLicense: r.CurrentProductName ?? "—",
                    CurrentCost: Math.Round(r.CurrentMonthlyCost ?? 0m, 2),
                    RecommendedLicense: r.RecommendedProductName ?? r.CurrentProductName ?? "—",
                    // OptimisedCost: use recommended price if available, else current price.
                    // Never show 0 — a 0 optimised cost with non-zero current cost falsely implies
                    // the licence becomes free. Only Remove recommendations genuinely cost 0.
                    OptimisedCost: r.RecommendationType == "Remove"
                        ? 0m
                        : Math.Round(r.RecommendedMonthlyCost ?? r.CurrentMonthlyCost ?? 0m, 2),
                    Savings: r.RecommendationType is "NoChange" or "AlreadyOptimal"
                        ? 0m
                        : Math.Round(r.MonthlySaving, 2),
                    AnnualSavings: r.RecommendationType is "NoChange" or "AlreadyOptimal"
                        ? 0m
                        : Math.Round(r.AnnualSaving, 2),
                    SavingPercent: r.RecommendationType is "NoChange" or "AlreadyOptimal"
                        ? 0m
                        : Math.Round(r.SavingPercent, 1),
                    RecommendationType: r.RecommendationType,
                    Status: r.Status,
                    Reason: r.Reason
                ))
                .ToList();

            _logger.LogInformation(
                "OptimizationPage — tenant {TenantId}, filter={Filter}, " +
                "{Total} rows, totalSaving={Saving:F2}, caller {UserId}",
                tenantId, filter ?? "none", allMatching.Count, totalSaving, GetCurrentUserId());

            return Ok(new OptimizationPageResponse(
                Summary: new OptimizationSummary(
                    TotalCurrentCost: Math.Round(totalCurrentCost, 2),
                    TotalOptimisedCost: Math.Round(totalOptimisedCost, 2),
                    TotalSavings: Math.Round(totalSaving, 2),
                    SavingPercent: savingPct,
                    TotalUsers: allMatching.Count,
                    UsersWithSavings: allMatching.Count(r => r.MonthlySaving > 0),
                    PendingApprovals: allMatching.Count(r => r.Status == "Pending"),
                    ApprovedCount: allMatching.Count(r => r.Status == "Approved"),
                    DismissedCount: allMatching.Count(r => r.Status == "Dismissed")
                ),
                Rows: pagedItems,
                Total: allMatching.Count,
                Page: page,
                Limit: limit,
                Pages: (int)Math.Ceiling((double)allMatching.Count / limit)
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/optimization/recommendations/me
        // platform_user — get own licence recommendation.
        // Returns the single recommendation for the authenticated user's UPN.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize]
        [HttpGet("recommendations/me")]
        [ProducesResponseType(typeof(UserLicenseRecommendation), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<UserLicenseRecommendation>> GetMyRecommendation()
        {
            var upn = GetCallerUpn();
            if (string.IsNullOrWhiteSpace(upn))
                return BadRequest(new ErrorResponse(
                    "UPN claim (upn / preferred_username / email) not found in token."));

            var rec = await _context.UserLicenseRecommendations
                .FirstOrDefaultAsync(r => r.UserPrincipalName == upn);

            if (rec is null)
                return NotFound(new ErrorResponse(
                    $"No licence recommendation found for '{upn}'. " +
                    "Run the optimisation engine first."));

            return Ok(rec);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // POST /api/optimization/recommendations/{id}/approve
        // Approve a recommendation (marks it for application).
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanApplyOptimization")]
        [HttpPost("recommendations/{id:guid}/approve")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult> Approve(Guid id)
        {
            var rec = await _context.UserLicenseRecommendations.FindAsync(id);
            if (rec is null) return NotFound();

            rec.Status = "Approved";
            rec.ApprovedAt = DateTimeOffset.UtcNow;
            rec.ApprovedBy = GetCurrentUserId();
            rec.UpdatedAt = DateTimeOffset.UtcNow;

            await _context.SaveChangesAsync();
            return NoContent();
        }

        // ══════════════════════════════════════════════════════════════════════════
        // POST /api/optimization/recommendations/{id}/dismiss
        // Dismiss a recommendation (it will not be applied).
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanViewOptimization")]
        [HttpPost("recommendations/{id:guid}/dismiss")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult> Dismiss(Guid id)
        {
            var rec = await _context.UserLicenseRecommendations.FindAsync(id);
            if (rec is null) return NotFound();

            rec.Status = "Dismissed";
            rec.DismissedAt = DateTimeOffset.UtcNow;
            rec.DismissedBy = GetCurrentUserId();
            rec.UpdatedAt = DateTimeOffset.UtcNow;

            await _context.SaveChangesAsync();
            return NoContent();
        }

        // ══════════════════════════════════════════════════════════════════════════
        // POST /api/optimization/recommendations/approve-all/{tenantId}
        // Approve all Pending recommendations for a tenant at once.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanApplyOptimization")]
        [HttpPost("recommendations/approve-all/{tenantId:guid}")]
        [ProducesResponseType(typeof(BulkActionResult), StatusCodes.Status200OK)]
        public async Task<ActionResult<BulkActionResult>> ApproveAll(Guid tenantId)
        {
            var userId = GetCurrentUserId();
            var now = DateTimeOffset.UtcNow;

            var pending = await _context.UserLicenseRecommendations
                .Where(r => r.TenantId == tenantId && r.Status == "Pending"
                         && r.RecommendationType != "AlreadyOptimal"
                         && r.RecommendationType != "NoChange")
                .ToListAsync();

            foreach (var rec in pending)
            {
                rec.Status = "Approved";
                rec.ApprovedAt = now;
                rec.ApprovedBy = userId;
                rec.UpdatedAt = now;
            }

            await _context.SaveChangesAsync();
            return Ok(new BulkActionResult(pending.Count, "Approved"));
        }

        private Guid? GetCurrentUserId()
        {
            var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User.FindFirst("sub")?.Value;
            return Guid.TryParse(claim, out var id) ? id : null;
        }

        /// <summary>
        /// Returns the UPN of the authenticated user from JWT claims.
        /// Checks upn → preferred_username → email in order.
        /// Used to scope platform_user access to their own recommendation.
        /// </summary>
        private string? GetCallerUpn()
            => User.FindFirst("upn")?.Value
            ?? User.FindFirst("preferred_username")?.Value
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
            ?? User.FindFirst("email")?.Value;
    }
}
