using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;

namespace LPCS.LicenseService.Controllers
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESELLER PANEL — 3 controllers
    //
    //  1. GET /api/reseller/dashboard/{resellerId}
    //     KPIs:  Total Tenants, Total Users, Monthly Spend, Savings Potential
    //     Charts: Tenant-wise spend (bar), Savings trend (last 6 months)
    //
    //  2. GET /api/reseller/tenants/{resellerId}
    //     Table: TenantName, UsersCount, LicensesAssigned, Spend, Savings
    //     Actions: Add Tenant (POST /api/admin/register/tenant), Connect, View Details
    //
    //  3. GET  /api/reseller/pricing/{resellerId}
    //     POST /api/reseller/pricing/{resellerId}
    //     Table: LicenseName, BasePrice, Discount%, FinalPrice
    //
    //  4. GET /api/reseller/reports/{resellerId}
    //     Tenant-wise savings | Monthly spend | Optimization summary
    // ══════════════════════════════════════════════════════════════════════════════

    [ApiController]
    [Route("api/reseller")]
    [Authorize(Policy = "ResellerOrAbove")]
    public class ResellerDashboardController : ControllerBase
    {
        private readonly LicenseDbContext _context;
        private readonly ILogger<ResellerDashboardController> _logger;

        public ResellerDashboardController(
            LicenseDbContext context,
            ILogger<ResellerDashboardController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/reseller/dashboard/{resellerId}
        // KPI tiles + two chart datasets for the reseller home screen.
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("dashboard/{resellerId:guid}")]
        [ProducesResponseType(typeof(ResellerDashboard), StatusCodes.Status200OK)]
        public async Task<ActionResult<ResellerDashboard>> GetDashboard(Guid resellerId)
        {
            if (resellerId == Guid.Empty)
                return BadRequest(new ResellerError("resellerId must not be empty."));

            try
            {
                // FIX: previously loaded TenantOptimizationSummaries/TenantUsers
                // with NO filtering at all — every tenant on the ENTIRE platform,
                // not just this reseller's. resellerId was accepted as a route
                // parameter but never actually used to scope any query — a
                // cross-reseller data leak. Now resolved via TenantMirror (the
                // read-only mirror of AuthService's tenants table, same pattern
                // as ResellerMirror/TenantUser) BEFORE anything else runs.
                var tenantIdSet = await _context.Tenants
                    .Where(t => t.ResellerId == resellerId && t.IsActive)
                    .Select(t => t.Id)
                    .ToHashSetAsync();

                var summaries = await _context.TenantOptimizationSummaries
                    .Where(s => tenantIdSet.Contains(s.TenantId))
                    .ToListAsync();

                // ── Load all tenant user counts ───────────────────────────────────
                var userCountByTenant = await _context.TenantUsers
                    .Where(u => tenantIdSet.Contains(u.TenantId))
                    .GroupBy(u => u.TenantId)
                    .Select(g => new { TenantId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.TenantId, x => x.Count);

                var totalTenants = summaries.Count;
                var totalUsers = userCountByTenant.Values.Sum();
                var totalMonthlySpend = Math.Round(summaries.Sum(s => s.CurrentMonthlySpend), 2);
                var totalSavings = Math.Round(summaries.Sum(s => s.TotalMonthlySaving), 2);
                var savingPercent = totalMonthlySpend > 0
                    ? Math.Round(totalSavings / totalMonthlySpend * 100, 1) : 0m;

                // ── Chart 1: Tenant-wise spend (bar chart) ────────────────────────
                var spendByTenant = summaries
                    .OrderByDescending(s => s.CurrentMonthlySpend)
                    .Take(10)
                    .Select(s => new ResellerChartPoint(
                        Label: s.TenantId.ToString()[..8],   // short ID — front-end replaces with name
                        Value: Math.Round(s.CurrentMonthlySpend, 2),
                        TenantId: s.TenantId
                    ))
                    .ToList();

                // ── Chart 2: Savings trend (last 6 computed months) ───────────────
                // Uses ComputedAt date to group — shows how savings potential changed
                var savingsTrend = summaries
                    .Where(s => s.ComputedAt >= DateTimeOffset.UtcNow.AddMonths(-6))
                    .GroupBy(s => new { s.ComputedAt.Year, s.ComputedAt.Month })
                    .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
                    .Select(g => new ResellerChartPoint(
                        Label: $"{g.Key.Year}-{g.Key.Month:D2}",
                        Value: Math.Round(g.Sum(s => s.TotalMonthlySaving), 2),
                        TenantId: null
                    ))
                    .ToList();

                _logger.LogInformation(
                    "ResellerDashboard — reseller {ResellerId}: " +
                    "{Tenants} tenants, spend={Spend:F2}, savings={Savings:F2}",
                    resellerId, totalTenants, totalMonthlySpend, totalSavings);

                return Ok(new ResellerDashboard(
                    ResellerId: resellerId,
                    TotalTenants: totalTenants,
                    TotalUsers: totalUsers,
                    MonthlySpend: totalMonthlySpend,
                    SavingsPotential: totalSavings,
                    SavingPercent: savingPercent,
                    TenantWiseSpend: spendByTenant,
                    SavingsTrend: savingsTrend
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ResellerDashboard failed — reseller {ResellerId}", resellerId);
                return StatusCode(500, new ResellerError("An error occurred loading the dashboard."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/reseller/tenants/{resellerId}
        // Table: TenantName, UsersCount, LicensesAssigned, Spend, Savings
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("tenants/{resellerId:guid}")]
        [ProducesResponseType(typeof(PagedResponse<ResellerTenantRow>), StatusCodes.Status200OK)]
        public async Task<ActionResult<PagedResponse<ResellerTenantRow>>> GetTenants(
            Guid resellerId,
            [FromQuery] Guid[]? tenantIds = null,   // caller-provided list (from auth service)
            [FromQuery] string? search = null,
            [FromQuery] string? sortBy = null,   // spend | savings | users | name
            [FromQuery] int page = 1,
            [FromQuery] int limit = 50)
        {
            if (resellerId == Guid.Empty)
                return BadRequest(new ResellerError("resellerId must not be empty."));
            if (page < 1 || limit is < 1 or > 200)
                return BadRequest(new ResellerError("page >= 1, limit 1–200."));

            try
            {
                // FIX: resellerId was never used to scope this query — tenantIds
                // was OPTIONAL, so omitting it (or a caller supplying tenant IDs
                // belonging to a DIFFERENT reseller) returned unfiltered,
                // platform-wide data. The authoritative tenant list is now always
                // resolved from resellerId first; any caller-supplied tenantIds
                // narrows WITHIN that set (via Intersect) rather than replacing
                // it — a caller can never see a tenant outside their own reseller,
                // no matter what tenantIds they pass.
                var ownedTenantIds = await _context.Tenants
                    .Where(t => t.ResellerId == resellerId && t.IsActive)
                    .Select(t => t.Id)
                    .ToListAsync();

                var effectiveTenantIds = tenantIds is { Length: > 0 }
                    ? ownedTenantIds.Intersect(tenantIds).ToHashSet()
                    : ownedTenantIds.ToHashSet();

                var summaryQuery = _context.TenantOptimizationSummaries
                    .Where(s => effectiveTenantIds.Contains(s.TenantId));

                var summaries = await summaryQuery.ToListAsync();
                var tenantIdSet = summaries.Select(s => s.TenantId).ToHashSet();

                // User counts
                var userCounts = await _context.TenantUsers
                    .Where(u => tenantIdSet.Contains(u.TenantId))
                    .GroupBy(u => u.TenantId)
                    .Select(g => new { TenantId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.TenantId, x => x.Count);

                // Licence counts (distinct users with at least one assignment)
                var licenseCounts = await _context.UserLicenseAssignments
                    .Where(l => tenantIdSet.Contains(l.TenantId))
                    .GroupBy(l => l.TenantId)
                    .Select(g => new { TenantId = g.Key, Count = g.Select(l => l.TenantUserId).Distinct().Count() })
                    .ToDictionaryAsync(x => x.TenantId, x => x.Count);

                var rows = summaries.Select(s => new ResellerTenantRow(
                    TenantId: s.TenantId,
                    TenantName: s.TenantId.ToString()[..8],  // replaced by front-end with real name
                    UsersCount: userCounts.GetValueOrDefault(s.TenantId, 0),
                    LicensesAssigned: licenseCounts.GetValueOrDefault(s.TenantId, 0),
                    MonthlySpend: Math.Round(s.CurrentMonthlySpend, 2),
                    MonthlySavings: Math.Round(s.TotalMonthlySaving, 2),
                    SavingPercent: Math.Round(s.SavingPercent, 1),
                    LastOptimisedAt: s.ComputedAt
                )).ToList();

                // Search
                if (!string.IsNullOrWhiteSpace(search))
                {
                    var s2 = search.Trim().ToLower();
                    rows = rows.Where(r => r.TenantName.ToLower().Contains(s2)).ToList();
                }

                // Sort
                rows = sortBy?.ToLower() switch
                {
                    "spend" => rows.OrderByDescending(r => r.MonthlySpend).ToList(),
                    "savings" => rows.OrderByDescending(r => r.MonthlySavings).ToList(),
                    "users" => rows.OrderByDescending(r => r.UsersCount).ToList(),
                    _ => rows.OrderByDescending(r => r.MonthlySpend).ToList()
                };

                var total = rows.Count;
                var paged = rows.Skip((page - 1) * limit).Take(limit).ToList();

                return Ok(new PagedResponse<ResellerTenantRow>(
                    Total: total,
                    Page: page,
                    Limit: limit,
                    Pages: (int)Math.Ceiling((double)total / limit),
                    Items: paged
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ResellerTenants failed — reseller {ResellerId}", resellerId);
                return StatusCode(500, new ResellerError("An error occurred loading tenant list."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/reseller/pricing/{resellerId}
        //
        // Returns ALL SKUs from the active price list with their base price.
        // Reseller overrides (discounts / fixed prices) are overlaid on top.
        // If no override exists for a SKU, FinalPrice = BasePrice and
        // OverrideId is null — the full catalogue is always visible.
        //
        // Query params:
        //   ?currencyCode=EUR   (default EUR)
        //   ?onlyOverrides=true (show only SKUs that have an override)
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("pricing/{resellerId:guid}")]
        [ProducesResponseType(typeof(List<ResellerPricingRow>), StatusCodes.Status200OK)]
        public async Task<ActionResult<List<ResellerPricingRow>>> GetPricing(
            Guid resellerId,
            [FromQuery] string currencyCode = "EUR",
            [FromQuery] string? countryCode = "NL",
            [FromQuery] bool onlyOverrides = false)
        {
            if (resellerId == Guid.Empty)
                return BadRequest(new ResellerError("resellerId must not be empty."));

            try
            {
                var cur = currencyCode.ToUpperInvariant();

                // ── 1. Load ALL active price list items (full SKU catalogue) ──────
                var priceItems = await _context.PriceListItems
                    .Include(p => p.PriceList)
                    .Where(p => p.CurrencyCode == cur && p.PriceList.IsActive && p.PriceList.CountryCode == countryCode)
                    .OrderBy(p => p.ProductName)
                    .ToListAsync();

                //// Fallback: catalog ERP prices when no price sheet row exists
                //var catalogPrices = await _context.LicenseComponentMaps
                //    .Where(lc => lc.IsActive && lc.Purchasable)
                //    .ToListAsync();

                // ── 2. Load reseller overrides (may be empty — that is fine) ──────
                var overrides = await _context.ResellerPricingOverrides
                    .Where(o => o.ResellerId == resellerId && o.IsActive)
                    .ToListAsync();

                // Build override lookup with TWO keys per override:
                //   (a) override.SkuId  — may be a Partner Center string ID (CFQ7TTC0HL8Z/0001)
                //                         or a catalog sku_id (SPE_E3)
                //   (b) override.SkuPartNumber — if set, also index by part number
                //
                // pli.SkuId is the Microsoft GUID, pli.SkuPartNumber is the string ID.
                // The override was saved with whichever value the caller sent.
                // We must match regardless of which key form was used.
                var overrideMap = new Dictionary<string, ResellerPricingOverride>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var ov in overrides)
                {
                    overrideMap.TryAdd(ov.SkuId, ov);
                    if (!string.IsNullOrWhiteSpace(ov.SkuPartNumber))
                        overrideMap.TryAdd(ov.SkuPartNumber, ov);
                }

                // ── 3. Build rows — one per price list SKU ────────────────────────
                var rows = new List<ResellerPricingRow>();

                // From active price list
                // Match override by: pli.SkuId (GUID) OR pli.SkuPartNumber (string ID e.g. CFQ7TTC0HL8Z/0001)
                foreach (var item in priceItems)
                {
                    overrideMap.TryGetValue(item.SkuId, out var ov);
                    if (ov is null && !string.IsNullOrWhiteSpace(item.SkuPartNumber))
                        overrideMap.TryGetValue(item.SkuPartNumber, out ov);

                    var basePrice = item.PartnerPrice;
                    var finalPrice = ov?.FixedPrice.HasValue == true
                        ? ov.FixedPrice!.Value
                        : item.ErpPrice;   // no override → full list price

                    var IsOverride = ov?.FixedPrice.HasValue == true ? true : false;

                    if (onlyOverrides && ov is null) continue;
                    /*
                    rows.Add(new ResellerPricingRow(
                        OverrideId: ov?.Id,
                        SkuId: item.SkuId,
                        SkuPartNumber : item.SkuPartNumber,
                        LicenseName: item.ProductName ?? item.SkuPartNumber ?? item.SkuId,
                        BasePrice: Math.Round(basePrice, 2),
                        DiscountPercent: ov?.DiscountPercent ?? 0,
                        FixedPrice: ov?.FixedPrice,
                        FinalPrice: Math.Round(finalPrice, 2),
                        CurrencyCode: cur,
                        Notes: ov?.Notes,
                        ValidFrom: ov?.ValidFrom,
                        ValidTo: ov?.ValidTo
                    ));
                    */
                    rows.Add(new ResellerPricingRow(
                        OverrideId: ov?.Id,
                        SkuId: item.SkuId,
                        ProductName: item.ProductName,
                        SkuPartNumber: item.SkuPartNumber,
                        PartnerPrice: basePrice,
                        ErpPrice: finalPrice,
                        Segment: item.Segment,
                        CurrencyCode: cur,
                        Notes: ov?.Notes,
                        ValidFrom: ov?.ValidFrom,
                        ValidTo: ov?.ValidTo,
                        IsOverride: IsOverride
                    ));
                }

                //// ── 4. Add catalog-only SKUs not in price list (ERP fallback) ────
                //var priceListSkuIds = priceItems.Select(p => p.SkuId).ToHashSet();
                //foreach (var cat in catalogPrices.Where(lc => !priceListSkuIds.Contains(lc.SkuId)))
                //{
                //    // Match override by catalog sku_id (e.g. SPE_E3)
                //    overrideMap.TryGetValue(cat.SkuId, out var ov);
                //    if (onlyOverrides && ov is null) continue;

                //    var basePrice = cat.ErpCommercial;
                //    var finalPrice = ov?.FixedPrice ?? (ov?.DiscountPercent.HasValue == true
                //        ? basePrice * (1 - ov.DiscountPercent!.Value / 100)
                //        : basePrice);

                //    rows.Add(new ResellerPricingRow(
                //        OverrideId: ov?.Id,
                //        SkuId: cat.SkuId,
                //        LicenseName: cat.ProductName,
                //        BasePrice: Math.Round(basePrice, 2),
                //        DiscountPercent: ov?.DiscountPercent,
                //        FixedPrice: ov?.FixedPrice,
                //        FinalPrice: Math.Round(finalPrice, 2),
                //        CurrencyCode: cur,
                //        Notes: ov?.Notes,
                //        ValidFrom: ov?.ValidFrom,
                //        ValidTo: ov?.ValidTo
                //    ));
                //}

                _logger.LogInformation(
                    "ResellerPricing — reseller {ResellerId}: {Total} SKUs, {Overrides} with overrides",
                    resellerId, rows.Count, rows.Count(r => r.OverrideId.HasValue));

                //return Ok(rows.OrderBy(r => r.LicenseName).ToList());
                return Ok(rows.OrderBy(r => r.ProductName).ToList());

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ResellerPricing failed — reseller {ResellerId}", resellerId);
                return StatusCode(500, new ResellerError("An error occurred loading pricing."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/reseller/reports/{resellerId}
        // Three report sections in one call:
        //   1. tenantSavings  — per-tenant savings sorted by potential
        //   2. monthlySpend   — last 6 months rolling spend per tenant
        //   3. optimizationSummary — aggregate optimization KPIs
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("reports/{resellerId:guid}")]
        [ProducesResponseType(typeof(ResellerReports), StatusCodes.Status200OK)]
        public async Task<ActionResult<ResellerReports>> GetReports(
            Guid resellerId,
            [FromQuery] Guid[]? tenantIds = null,
            [FromQuery] string currencyCode = "EUR")
        {
            if (resellerId == Guid.Empty)
                return BadRequest(new ResellerError("resellerId must not be empty."));

            try
            {
                // FIX: same class of bug as GetTenants — resellerId was never
                // used to scope this query. Authoritative tenant list resolved
                // first, any caller-supplied tenantIds narrows WITHIN it.
                var ownedTenantIds = await _context.Tenants
                    .Where(t => t.ResellerId == resellerId && t.IsActive)
                    .Select(t => t.Id)
                    .ToListAsync();

                var effectiveTenantIds = tenantIds is { Length: > 0 }
                    ? ownedTenantIds.Intersect(tenantIds).ToHashSet()
                    : ownedTenantIds.ToHashSet();

                var summaryQuery = _context.TenantOptimizationSummaries
                    .Where(s => effectiveTenantIds.Contains(s.TenantId));

                var summaries = await summaryQuery.OrderByDescending(s => s.TotalMonthlySaving).ToListAsync();

                // ── Report 1: Tenant-wise savings ──────────────────────────────────
                var tenantSavings = summaries.Select(s => new TenantSavingsRow(
                    TenantId: s.TenantId,
                    TenantName: s.TenantId.ToString()[..8],
                    CurrentSpend: Math.Round(s.CurrentMonthlySpend, 2),
                    OptimisedSpend: Math.Round(s.CurrentMonthlySpend - s.TotalMonthlySaving, 2),
                    MonthlySavings: Math.Round(s.TotalMonthlySaving, 2),
                    AnnualSavings: Math.Round(s.TotalAnnualSaving, 2),
                    SavingPercent: Math.Round(s.SavingPercent, 1),
                    UsersAnalyzed: s.TotalUsersAnalyzed,
                    UsersWithSavings: s.UsersWithSavings,
                    LastRunAt: s.ComputedAt
                )).ToList();

                // ── Report 2: Monthly spend (last 6 months per tenant) ─────────────
                var monthlySpend = summaries
                    .GroupBy(s => new { s.ComputedAt.Year, s.ComputedAt.Month })
                    .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
                    .TakeLast(6)
                    .Select(g => new MonthlySpendRow(
                        Period: $"{g.Key.Year}-{g.Key.Month:D2}",
                        TotalSpend: Math.Round(g.Sum(s => s.CurrentMonthlySpend), 2),
                        TotalSavings: Math.Round(g.Sum(s => s.TotalMonthlySaving), 2),
                        TenantCount: g.Count()
                    ))
                    .ToList();

                // ── Report 3: Optimization summary ────────────────────────────────
                // FIX: was filtering directly on the raw (client-supplied,
                // unvalidated) tenantIds parameter — bypassing the resellerId
                // scoping applied above entirely. Now uses effectiveTenantIds,
                // same authoritative + intersected set as the rest of this method.
                var totalRecs = await _context.UserLicenseRecommendations
                    .Where(r => effectiveTenantIds.Contains(r.TenantId))
                    .GroupBy(r => r.Status)
                    .Select(g => new { Status = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Status, x => x.Count);

                var optSummary = new OptimizationSummaryReport(
                    TotalTenantsAnalyzed: summaries.Count,
                    TotalUsersAnalyzed: summaries.Sum(s => s.TotalUsersAnalyzed),
                    TotalUsersWithSavings: summaries.Sum(s => s.UsersWithSavings),
                    TotalInactiveUsers: summaries.Sum(s => s.InactiveUsers),
                    TotalCurrentSpend: Math.Round(summaries.Sum(s => s.CurrentMonthlySpend), 2),
                    TotalOptimisedSpend: Math.Round(summaries.Sum(s => s.CurrentMonthlySpend - s.TotalMonthlySaving), 2),
                    TotalMonthlySavings: Math.Round(summaries.Sum(s => s.TotalMonthlySaving), 2),
                    TotalAnnualSavings: Math.Round(summaries.Sum(s => s.TotalAnnualSaving), 2),
                    SavingPercent: summaries.Sum(s => s.CurrentMonthlySpend) > 0
                        ? Math.Round(summaries.Sum(s => s.TotalMonthlySaving) /
                                     summaries.Sum(s => s.CurrentMonthlySpend) * 100, 1) : 0m,
                    PendingRecommendations: totalRecs.GetValueOrDefault("Pending", 0),
                    ApprovedRecommendations: totalRecs.GetValueOrDefault("Approved", 0),
                    AppliedRecommendations: totalRecs.GetValueOrDefault("Applied", 0),
                    DismissedRecommendations: totalRecs.GetValueOrDefault("Dismissed", 0),
                    CurrencyCode: currencyCode
                );

                _logger.LogInformation(
                    "ResellerReports — reseller {ResellerId}: {Tenants} tenants, " +
                    "totalSavings={Savings:F2}",
                    resellerId, summaries.Count, optSummary.TotalMonthlySavings);

                return Ok(new ResellerReports(
                    ResellerId: resellerId,
                    CurrencyCode: currencyCode,
                    TenantSavings: tenantSavings,
                    MonthlySpend: monthlySpend,
                    OptimizationSummary: optSummary
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ResellerReports failed — reseller {ResellerId}", resellerId);
                return StatusCode(500, new ResellerError("An error occurred generating reports."));
            }
        }
    }


}