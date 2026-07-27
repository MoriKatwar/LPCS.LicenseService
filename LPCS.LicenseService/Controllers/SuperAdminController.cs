using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace LPCS.LicenseService.Controllers
{
    // ══════════════════════════════════════════════════════════════════════════════
    // SUPER ADMIN CONTROLLER
    //
    // All endpoints require super_admin role.
    // Uses lpcs_data (LicenseDbContext) for license/pricing data.
    // Reseller/Tenant/User counts are read from lpcs_data summary tables.
    //
    // Sections:
    //   1. GET /api/superadmin/dashboard        — platform-wide KPIs + charts
    //   2. GET /api/superadmin/resellers        — reseller list with counts
    //   3. GET /api/superadmin/tenants          — global tenant list with spend/savings
    //   4. GET /api/superadmin/licenses         — license catalog with features
    //      PUT /api/superadmin/licenses/{skuId} — update catalog entry
    //   5. GET /api/superadmin/pricing          — all SKUs with base + override prices
    //      PUT /api/superadmin/pricing/{skuId}  — set/update reseller base price
    // ══════════════════════════════════════════════════════════════════════════════

    [ApiController]
    [Route("api/superadmin")]
    [Authorize(Policy = "SuperAdminOnly")]
    public class SuperAdminController : ControllerBase
    {
        private readonly LicenseDbContext _context;
        private readonly ILogger<SuperAdminController> _logger;

        public SuperAdminController(
            LicenseDbContext context,
            ILogger<SuperAdminController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 1. PLATFORM DASHBOARD
        // GET /api/superadmin/dashboard
        //
        // Returns platform-wide KPI cards and chart data.
        // Data sourced from tenant_optimization_summaries (aggregated per tenant).
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("dashboard")]
        [ProducesResponseType(typeof(SuperAdminDashboard), StatusCodes.Status200OK)]
        public async Task<ActionResult<SuperAdminDashboard>> GetDashboard()
        {
            try
            {
                // ── KPIs from optimization summaries ──────────────────────────────
                var summaries = await _context.TenantOptimizationSummaries.ToListAsync();

                var totalMonthlySpend = summaries.Sum(s => s.CurrentMonthlySpend);
                var totalSavings = summaries.Sum(s => s.TotalMonthlySaving);
                var totalLicenses = await _context.UserLicenseAssignments.CountAsync();

                // Distinct tenant and reseller counts from summaries
                var tenantIds = summaries.Select(s => s.TenantId).Distinct().ToList();
                var tenantCount = tenantIds.Count;

                // User count — sum of analyzed users across all tenants
                var totalUsers = summaries.Sum(s => s.TotalUsersAnalyzed);

                // Reseller count — from resellers table (lpcs_auth mirror, read-only)
                // This is always accurate regardless of optimization settings configuration.
                var resellerCount = await _context.Resellers
                    .Where(r => r.IsActive)
                    .CountAsync();

                // ── License distribution chart ────────────────────────────────────
                // Group current licenses by product name across all recommendations
                var licenseGroups = await _context.UserLicenseRecommendations
                    .Where(r => r.CurrentProductName != null)
                    .GroupBy(r => r.CurrentProductName!)
                    .Select(g => new { Name = g.Key, Count = g.Count() })
                    .OrderByDescending(g => g.Count)
                    .Take(10)
                    .ToListAsync();

                var licenseDistChart = new ChartData(
                    Title: "License Distribution",
                    Labels: licenseGroups.Select(g => g.Name).ToList(),
                    Series: [new ChartSeries("Users", licenseGroups.Select(g => (decimal)g.Count).ToList())],
                    Annotations: licenseGroups.Select(g => $"{g.Count} users").ToList()
                );

                // ── Savings trend chart ───────────────────────────────────────────
                // Group tenants by savings bucket for a bar chart
                var savingsBuckets = summaries
                    .GroupBy(s => s.SavingPercent switch
                    {
                        >= 30 => "30%+ savings",
                        >= 20 => "20–30%",
                        >= 10 => "10–20%",
                        > 0 => "0–10%",
                        _ => "No savings"
                    })
                    .Select(g => new { Label = g.Key, Count = g.Count(), TotalSaving = g.Sum(s => s.TotalMonthlySaving) })
                    .OrderByDescending(g => g.TotalSaving)
                    .ToList();

                var savingsTrendChart = new ChartData(
                    Title: "Savings Distribution Across Tenants",
                    Labels: savingsBuckets.Select(g => g.Label).ToList(),
                    Series: [new ChartSeries("Tenants", savingsBuckets.Select(g => (decimal)g.Count).ToList()),
                         new ChartSeries("Monthly Saving (EUR)", savingsBuckets.Select(g => Math.Round(g.TotalSaving, 2)).ToList())],
                    Annotations: savingsBuckets.Select(g => $"{g.Count} tenants").ToList()
                );

                // ── Users growth chart ────────────────────────────────────────────
                // Users synced per month based on tenant_users synced_at timestamps
                var userGrowth = await _context.TenantUsers
                    .GroupBy(u => new { u.SyncedAt.Year, u.SyncedAt.Month })
                    .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                    .OrderBy(g => g.Year).ThenBy(g => g.Month)
                    .Take(12)
                    .ToListAsync();

                var growthLabels = userGrowth.Select(g => $"{g.Year}-{g.Month:D2}").ToList();
                var usersGrowthChart = new ChartData(
                    Title: "User Sync Growth",
                    Labels: growthLabels,
                    Series: [new ChartSeries("Users Synced", userGrowth.Select(g => (decimal)g.Count).ToList())],
                    Annotations: null
                );

                _logger.LogInformation(
                    "SuperAdmin dashboard — {Tenants} tenants, {Users} users, " +
                    "spend {Spend:F0}, savings {Savings:F0}",
                    tenantCount, totalUsers, totalMonthlySpend, totalSavings);

                return Ok(new SuperAdminDashboard(
                    KPIs: new SuperAdminKPIs(
                        TotalResellers: resellerCount,
                        TotalTenants: tenantCount,
                        TotalUsers: totalUsers,
                        TotalLicenses: totalLicenses,
                        TotalMonthlySpend: Math.Round(totalMonthlySpend, 2),
                        TotalPotentialSavings: Math.Round(totalSavings, 2),
                        TotalAnnualSavings: Math.Round(totalSavings * 12, 2),
                        SavingPercent: totalMonthlySpend > 0
                            ? Math.Round(totalSavings / totalMonthlySpend * 100, 1) : 0m
                    ),
                    LicenseDistribution: licenseDistChart,
                    SavingsTrend: savingsTrendChart,
                    UsersGrowth: usersGrowthChart
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin dashboard failed");
                return StatusCode(500, new ErrorResponse("Failed to load dashboard."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 2. RESELLER MANAGEMENT
        // GET /api/superadmin/resellers
        //
        // Returns reseller list with tenant count, user count, spend, and status.
        // Data from tenant_optimization_summaries aggregated per reseller.
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("resellers")]
        [ProducesResponseType(typeof(PagedSuperAdminResponse<SuperAdminResellerItem>), StatusCodes.Status200OK)]
        public async Task<ActionResult<PagedSuperAdminResponse<SuperAdminResellerItem>>> GetResellers(
            [FromQuery] string? search = null,
            [FromQuery] bool? isActive = null,
            [FromQuery] int page = 1,
            [FromQuery] int limit = 50)
        {
            if (page < 1 || limit is < 1 or > 200)
                return BadRequest(new ErrorResponse("page >= 1, limit 1–200."));

            try
            {
                // Load summaries grouped by tenantId — we need to join with reseller info
                // This controller has lpcs_data only; reseller names come from optimization_settings
                // which has resellerId. For actual names we join via settings.
                var summaries = await _context.TenantOptimizationSummaries
                    .ToListAsync();

                // Group by tenantId to get per-tenant metrics
                // Reseller info is keyed by resellerId from optimization_settings
                var resellerSettings = await _context.OptimizationSettings
                    .Where(s => s.ResellerId != null && s.TenantId == null)
                    .ToListAsync();

                // Build reseller aggregates from summaries
                // Since we don't have reseller names in lpcs_data, we use resellerId as key
                // The actual names come from AuthService — returned as IDs here for the front-end to resolve
                var tenantsByReseller = await _context.TenantOptimizationSummaries
                    .GroupBy(s => s.TenantId)
                    .Select(g => new { TenantId = g.Key, Spend = g.Sum(s => s.CurrentMonthlySpend) })
                    .ToListAsync();

                // Build reseller rows from optimization_settings (which have resellerId)
                var resellerRows = resellerSettings
                    .Select(rs => new SuperAdminResellerItem(
                        ResellerId: rs.ResellerId!.Value,
                        ResellerName: $"Reseller {rs.ResellerId.Value.ToString()[..8]}",
                        CompanyName: null,
                        TotalTenants: 0,
                        TotalUsers: 0,
                        MonthlySpend: 0,
                        SavingsPotential: 0,
                        IsActive: true
                    ))
                    .ToList();

                // If no reseller-level settings, derive from tenant summaries
                if (!resellerRows.Any())
                {
                    resellerRows = summaries
                        .GroupBy(s => s.TenantId)
                        .Select(g => new SuperAdminResellerItem(
                            ResellerId: g.Key,
                            ResellerName: $"Tenant {g.Key.ToString()[..8]}",
                            CompanyName: null,
                            TotalTenants: g.Count(),
                            TotalUsers: g.Sum(s => s.TotalUsersAnalyzed),
                            MonthlySpend: Math.Round(g.Sum(s => s.CurrentMonthlySpend), 2),
                            SavingsPotential: Math.Round(g.Sum(s => s.TotalMonthlySaving), 2),
                            IsActive: true
                        ))
                        .ToList();
                }

                if (!string.IsNullOrWhiteSpace(search))
                    resellerRows = resellerRows
                        .Where(r => r.ResellerName.Contains(search, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                if (isActive.HasValue)
                    resellerRows = resellerRows.Where(r => r.IsActive == isActive.Value).ToList();

                var total = resellerRows.Count;
                var paged = resellerRows.Skip((page - 1) * limit).Take(limit).ToList();

                return Ok(new PagedSuperAdminResponse<SuperAdminResellerItem>(
                    Total: total, Page: page, Limit: limit,
                    Pages: (int)Math.Ceiling((double)total / limit),
                    Items: paged,
                    Note: "ResellerName is a placeholder — join with AuthService GET /api/admin/resellers for full names."
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin resellers failed");
                return StatusCode(500, new ErrorResponse("Failed to load resellers."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 3. TENANT MANAGEMENT (Global View)
        // GET /api/superadmin/tenants
        //
        // All tenants across all resellers with spend and savings.
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("tenants")]
        [ProducesResponseType(typeof(PagedSuperAdminResponse<SuperAdminTenantItem>), StatusCodes.Status200OK)]
        public async Task<ActionResult<PagedSuperAdminResponse<SuperAdminTenantItem>>> GetTenants(
            [FromQuery] string? search = null,
            [FromQuery] decimal? minSavings = null,
            [FromQuery] int page = 1,
            [FromQuery] int limit = 50)
        {
            if (page < 1 || limit is < 1 or > 200)
                return BadRequest(new ErrorResponse("page >= 1, limit 1–200."));

            try
            {
                var summaries = await _context.TenantOptimizationSummaries
                    .ToListAsync();

                // Get user counts per tenant from tenant_users
                var userCounts = await _context.TenantUsers
                    .GroupBy(u => u.TenantId)
                    .Select(g => new { TenantId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(g => g.TenantId, g => g.Count);

                // Get license counts per tenant
                var licenseCounts = await _context.UserLicenseAssignments
                    .GroupBy(l => l.TenantId)
                    .Select(g => new { TenantId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(g => g.TenantId, g => g.Count);

                var tenantRows = summaries.Select(s => new SuperAdminTenantItem(
                    TenantId: s.TenantId,
                    TenantName: $"Tenant {s.TenantId.ToString()[..8]}",
                    ResellerName: null,
                    TotalUsers: userCounts.GetValueOrDefault(s.TenantId, 0),
                    LicensesCount: licenseCounts.GetValueOrDefault(s.TenantId, 0),
                    MonthlySpend: Math.Round(s.CurrentMonthlySpend, 2),
                    SavingsPotential: Math.Round(s.TotalMonthlySaving, 2),
                    SavingPercent: Math.Round(s.SavingPercent, 1),
                    LastOptimisedAt: s.ComputedAt
                )).ToList();

                if (minSavings.HasValue)
                    tenantRows = tenantRows.Where(t => t.SavingsPotential >= minSavings.Value).ToList();

                var total = tenantRows.Count;
                var paged = tenantRows
                    .OrderByDescending(t => t.SavingsPotential)
                    .Skip((page - 1) * limit).Take(limit).ToList();

                return Ok(new PagedSuperAdminResponse<SuperAdminTenantItem>(
                    Total: total, Page: page, Limit: limit,
                    Pages: (int)Math.Ceiling((double)total / limit),
                    Items: paged,
                    Note: "TenantName/ResellerName are placeholders — join with AuthService GET /api/admin/resellers/{id}/tenants for full names."
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin tenants failed");
                return StatusCode(500, new ErrorResponse("Failed to load tenants."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 4. LICENSE CONFIGURATION
        // GET /api/superadmin/licenses            — full catalog with features
        // PUT /api/superadmin/licenses/{skuId}    — update catalog entry
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("licenses")]
        [ProducesResponseType(typeof(List<LicenseConfigItem>), StatusCodes.Status200OK)]
        public async Task<ActionResult<List<LicenseConfigItem>>> GetLicenses(
            [FromQuery] string? tier = null,
            [FromQuery] string? search = null)
        {
            try
            {
                var query = _context.LicenseComponentMaps
                    .Where(l => l.IsActive)
                    .AsQueryable();

                if (!string.IsNullOrWhiteSpace(tier))
                    query = query.Where(l => l.Tier == tier);

                if (!string.IsNullOrWhiteSpace(search))
                    query = query.Where(l => l.ProductName.ToLower().Contains(search.ToLower()));

                var catalog = await query
                    .OrderBy(l => l.SortOrder)
                    .ToListAsync();

                var items = catalog.Select(l =>
                {
                    // Parse includes_json to extract capability flags
                    var includes = ParseJsonArray(l.IncludesJson);
                    return new LicenseConfigItem(
                        SkuId: l.SkuId,
                        LicenseName: l.ProductName,
                        SkuType: l.SkuType,
                        Tier: l.Tier,
                        UserType: l.UserType ?? "E",
                        MaxQty: l.MaxQty == 0 ? null : l.MaxQty,
                        Purchasable: l.Purchasable,
                        // Included features (derived from includes_json capability list)
                        Features: new LicenseFeatures(
                            Exchange: ContainsFeature(includes, "ExOnline"),
                            Teams: ContainsFeature(includes, "Teams") || l.SkuId.Contains("Teams"),
                            OneDrive: ContainsFeature(includes, "ODFB") || ContainsFeature(includes, "OneDrive"),
                            SharePoint: ContainsFeature(includes, "SPO"),
                            OfficeApps: ContainsFeature(includes, "O365_ProPlus") || ContainsFeature(includes, "ProPlus"),
                            AdvancedSecurity: ContainsFeature(includes, "ATA") || ContainsFeature(includes, "Defender"),
                            AdvancedCompliance: ContainsFeature(includes, "AAD_P2") || ContainsFeature(includes, "Compliance")
                        ),
                        // Mapping rules — which activity profile features this SKU satisfies
                        MappingRules: new LicenseMappingRules(
                            MinimumTier: l.Tier,
                            IncludedSkuIds: includes,
                            AliasSkuIds: ParseJsonArray(l.AliasesJson)
                        ),
                        ErpCommercial: l.ErpCommercial,
                        ErpCharity: l.ErpCharity,
                        SortOrder: l.SortOrder
                    );
                }).ToList();

                return Ok(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin licenses failed");
                return StatusCode(500, new ErrorResponse("Failed to load license catalog."));
            }
        }

        [HttpPut("licenses/{skuId}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> UpdateLicense(
            string skuId,
            [FromBody] UpdateLicenseRequest request)
        {
            try
            {
                var entry = await _context.LicenseComponentMaps
                    .FirstOrDefaultAsync(l => l.SkuId == skuId);

                if (entry is null)
                    return NotFound(new ErrorResponse($"SKU '{skuId}' not found in catalog."));

                if (!string.IsNullOrWhiteSpace(request.ProductName))
                    entry.ProductName = request.ProductName;

                if (request.ErpCommercial.HasValue)
                    entry.ErpCommercial = request.ErpCommercial.Value;

                if (request.ErpCharity.HasValue)
                    entry.ErpCharity = request.ErpCharity.Value;

                if (request.SortOrder.HasValue)
                    entry.SortOrder = request.SortOrder.Value;

                if (request.IsActive.HasValue)
                    entry.IsActive = request.IsActive.Value;

                entry.UpdatedAt = DateTimeOffset.UtcNow;
                await _context.SaveChangesAsync();

                _logger.LogInformation("SuperAdmin: license {SkuId} updated", skuId);
                return NoContent();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin UpdateLicense {SkuId} failed", skuId);
                return StatusCode(500, new ErrorResponse("Failed to update license."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // 5. PRICING MANAGEMENT
        // ══════════════════════════════════════════════════════════════════════════
        // PRICING — Super Admin Platform Override
        //
        //   GET    /api/superadmin/pricing              — all SKUs with all price layers
        //   PUT    /api/superadmin/pricing/{skuId}      — set/update SA override price
        //   DELETE /api/superadmin/pricing/{skuId}      — remove SA override (revert to PriceList)
        //   POST   /api/superadmin/pricing/reseller-override — set reseller override
        //   DELETE /api/superadmin/pricing/reseller-override/{id} — remove reseller override
        //
        // Price resolution chain (highest → lowest):
        //   TenantPricingOverride → ResellerPricingOverride
        //   → SuperAdminPricingOverride  ← set here, NEVER overwritten by import
        //   → PriceListItem.list_price   ← written by Partner Center import only
        //   → LicenseComponentMap.erp_commercial  ← catalog fallback
        // ══════════════════════════════════════════════════════════════════════════

        // ── GET /api/superadmin/pricing ───────────────────────────────────────────
        /// <summary>
        /// All active SKUs with every price layer:
        ///   importedListPrice     — raw Partner Center import (read-only)
        ///   superAdminOverride    — platform price set by super admin (protected from import)
        ///   effectiveBasePrice    — SA override if set, else PriceList, else catalog ERP
        ///   resellerOverrides[]   — per-reseller fixed or discount overrides
        ///   catalogErpEur         — always-available fallback from license_component_map
        /// </summary>
        [HttpGet("pricing")]
        [ProducesResponseType(typeof(List<SuperAdminPricingItem>), StatusCodes.Status200OK)]
        public async Task<ActionResult<List<SuperAdminPricingItem>>> GetPricing(
            [FromQuery] string? search = null,
            [FromQuery] string? tier = null,
            [FromQuery] bool overridesOnly = false)   // true → only SKUs with an SA override
        {
            try
            {
                var catalog = await _context.LicenseComponentMaps
                    .Where(l => l.IsActive)
                    .OrderBy(l => l.SortOrder)
                    .ToListAsync();

                // Latest active price list items (Partner Center import)
                var activePriceListId = await _context.PriceLists
                    .Where(pl => pl.IsActive)
                    .OrderByDescending(pl => pl.EffectiveDate)
                    .Select(pl => (Guid?)pl.Id)
                    .FirstOrDefaultAsync();

                var priceListItems = activePriceListId.HasValue
                    ? await _context.PriceListItems
                        .Where(p => p.PriceListId == activePriceListId.Value)
                        .ToListAsync()
                    : new List<PriceListItem>();

                var priceMap = priceListItems
                    .GroupBy(p => p.SkuPartNumber ?? p.SkuId)
                    .ToDictionary(g => g.Key, g => g.First());

                // Super admin overrides (protected from import)
                var saOverrides = await _context.SuperAdminPricingOverrides
                    .Where(o => o.IsActive)
                    .ToDictionaryAsync(o => o.SkuId);

                // Reseller overrides
                var resellerOverrides = await _context.ResellerPricingOverrides
                    .Where(o => o.IsActive)
                    .ToListAsync();

                var resellerOverridesBySkuId = resellerOverrides
                    .GroupBy(o => o.SkuId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                // Apply filters
                if (!string.IsNullOrWhiteSpace(tier))
                    catalog = catalog.Where(l => l.Tier == tier).ToList();

                if (!string.IsNullOrWhiteSpace(search))
                    catalog = catalog.Where(l =>
                        l.ProductName.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();

                if (overridesOnly)
                    catalog = catalog.Where(l => saOverrides.ContainsKey(l.SkuId)).ToList();

                var items = catalog.Select(l =>
                {
                    priceMap.TryGetValue(l.SkuId, out var pli);
                    saOverrides.TryGetValue(l.SkuId, out var sao);
                    resellerOverridesBySkuId.TryGetValue(l.SkuId, out var resellerOvList);

                    var importedListPrice = pli?.ListPrice;                          // raw PC import
                    var effectiveBase = sao?.OverridePrice                      // SA override wins
                                         ?? importedListPrice                        // else PC import
                                         ?? l.ErpCommercial;                         // else catalog ERP

                    var priceSource = sao is not null ? "SuperAdminOverride"
                                    : pli is not null ? "PartnerCenterImport"
                                    : "CatalogERP";

                    return new SuperAdminPricingItem(
                        SkuId: l.SkuId,
                        SkuPartNumber: l.SkuId,
                        LicenseName: l.ProductName,
                        Tier: l.Tier,
                        SkuType: l.SkuType,
                        UserType: l.UserType ?? "E",

                        // Price layers — all visible to super admin
                        ImportedListPrice: importedListPrice,        // raw PC — never modified by SA
                        SuperAdminOverride: sao is not null
                            ? new SuperAdminOverrideDetail(
                                Id: sao.Id,
                                OverridePrice: sao.OverridePrice,
                                CurrencyCode: sao.CurrencyCode,
                                Notes: sao.Notes,
                                CreatedAt: sao.CreatedAt,
                                UpdatedAt: sao.UpdatedAt)
                            : null,
                        EffectiveBasePrice: Math.Round(effectiveBase, 4),
                        PartnerPrice: pli?.PartnerPrice,
                        CatalogErpEur: l.ErpCommercial,
                        CatalogCharityEur: l.ErpCharity,
                        CurrencyCode: sao?.CurrencyCode ?? pli?.CurrencyCode ?? "EUR",
                        PriceSourceLevel: priceSource,
                        ResellerOverrides: resellerOvList?.Select(o => new PricingOverrideItem(
                            Id: o.Id,
                            ResellerId: o.ResellerId,
                            DiscountPercent: o.DiscountPercent,
                            FixedPrice: o.FixedPrice,
                            Notes: o.Notes,
                            ValidFrom: o.ValidFrom,
                            ValidTo: o.ValidTo,
                            IsActive: o.IsActive
                        )).ToList() ?? new List<PricingOverrideItem>()
                    );
                }).ToList();

                return Ok(items);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin pricing failed");
                return StatusCode(500, new ErrorResponse("Failed to load pricing."));
            }
        }

        // ── PUT /api/superadmin/pricing/{skuId} ───────────────────────────────────
        /// <summary>
        /// Set or update the super admin platform price override for a SKU.
        /// This price is NEVER overwritten by a Partner Center price list import.
        /// It sits between PriceList and reseller overrides in the resolution chain.
        /// </summary>
        [HttpPut("pricing/{skuId}")]
        [ProducesResponseType(typeof(SuperAdminOverrideDetail), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<ActionResult<SuperAdminOverrideDetail>> SetSuperAdminOverride(
            string skuId,
            [FromBody] SetSuperAdminPriceRequest request)
        {
            if (request.OverridePrice <= 0)
                return BadRequest(new ErrorResponse("OverridePrice must be greater than 0."));

            //var entry = await _context.LicenseComponentMaps
            //    .FirstOrDefaultAsync(l => l.SkuId == skuId || l.SkuId == request.SkuPartNumber);

            //if (entry is null)
            //    return NotFound(new ErrorResponse($"SKU '{skuId}' not found in catalog."));

            var userId = GetCurrentUserId();
            var now = DateTimeOffset.UtcNow;

            var existing = await _context.SuperAdminPricingOverrides
                .FirstOrDefaultAsync(o => o.SkuId == skuId);

            if (existing is not null)
            {
                // Update
                existing.OverridePrice = request.OverridePrice;
                existing.CurrencyCode = request.CurrencyCode ?? "EUR";
                existing.Notes = request.Notes;
                existing.IsActive = true;
                existing.UpdatedBy = userId ?? Guid.Empty;
                existing.UpdatedAt = now;
            }
            else
            {
                // Insert
                existing = new SuperAdminPricingOverride
                {
                    Id = Guid.NewGuid(),
                    SkuId = request.SkuPartNumber,
                    SkuPartNumber = request.SkuPartNumber,
                    OverridePrice = request.OverridePrice,
                    CurrencyCode = request.CurrencyCode ?? "EUR",
                    Notes = request.Notes,
                    IsActive = true,
                    CreatedBy = userId ?? Guid.Empty,
                    UpdatedBy = userId ?? Guid.Empty,
                    CreatedAt = now,
                    UpdatedAt = now,
                };
                _context.SuperAdminPricingOverrides.Add(existing);
            }

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "SuperAdmin: price override for {SkuId} set to {Price} {Currency} by {UserId}",
                skuId, request.OverridePrice, request.CurrencyCode ?? "EUR", userId);

            return Ok(new SuperAdminOverrideDetail(
                existing.Id, existing.OverridePrice,
                existing.CurrencyCode, existing.Notes,
                existing.CreatedAt, existing.UpdatedAt));
        }

        // ── DELETE /api/superadmin/pricing/{skuId} ────────────────────────────────
        /// <summary>
        /// Remove the super admin price override for a SKU.
        /// After deletion, the price falls back to the Partner Center PriceList import.
        /// </summary>
        [HttpDelete("pricing/{skuId}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> RemoveSuperAdminOverride(string skuId)
        {
            var existing = await _context.SuperAdminPricingOverrides
                .FirstOrDefaultAsync(o => o.SkuId == skuId && o.IsActive);

            if (existing is null)
                return NotFound(new ErrorResponse($"No active super admin override for SKU '{skuId}'."));

            existing.IsActive = false;
            existing.UpdatedBy = GetCurrentUserId() ?? Guid.Empty;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "SuperAdmin: price override for {SkuId} removed — reverting to PriceList.", skuId);

            return NoContent();
        }

        // ── PUT /api/superadmin/pricing/{skuId}/catalog — update catalog ERP fallback
        [HttpPut("pricing/{skuId}/catalog")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> UpdateCatalogErp(
            string skuId,
            [FromBody] UpdateBasePriceRequest request)
        {
            var entry = await _context.LicenseComponentMaps
                .FirstOrDefaultAsync(l => l.SkuId == skuId);

            if (entry is null)
                return NotFound(new ErrorResponse($"SKU '{skuId}' not found."));

            if (request.ErpCommercial.HasValue) entry.ErpCommercial = request.ErpCommercial.Value;
            if (request.ErpCharity.HasValue) entry.ErpCharity = request.ErpCharity.Value;
            entry.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "SuperAdmin: catalog ERP for {SkuId} updated to {Price} EUR", skuId, entry.ErpCommercial);

            return NoContent();
        }

        [HttpPost("pricing/reseller-override")]
        [ProducesResponseType(typeof(PricingOverrideItem), StatusCodes.Status201Created)]
        public async Task<IActionResult> SetResellerOverride(
            [FromBody] SetResellerOverrideRequest request)
        {
            if (request.ResellerId == Guid.Empty)
                return BadRequest(new ErrorResponse("ResellerId required."));
            if (string.IsNullOrWhiteSpace(request.SkuId))
                return BadRequest(new ErrorResponse("SkuId required."));
            if (!request.DiscountPercent.HasValue && !request.FixedPrice.HasValue)
                return BadRequest(new ErrorResponse("Provide either DiscountPercent or FixedPrice."));

            try
            {
                // Upsert — deactivate existing (match on SkuId OR SkuPartNumber)
                var existing = await _context.ResellerPricingOverrides
                    .Where(o => o.ResellerId == request.ResellerId && o.IsActive &&
                                (o.SkuId == request.SkuId ||
                                 (request.SkuId != null && o.SkuPartNumber == request.SkuId)))
                    .ToListAsync();
                foreach (var e in existing) { e.IsActive = false; e.UpdatedAt = DateTimeOffset.UtcNow; }

                var now = DateTimeOffset.UtcNow;
                var newOverride = new ResellerPricingOverride
                {
                    Id = Guid.NewGuid(),
                    ResellerId = request.ResellerId,
                    SkuId = request.SkuId,
                    DiscountPercent = request.DiscountPercent,
                    FixedPrice = request.FixedPrice,
                    Notes = request.Notes,
                    ValidFrom = request.ValidFrom,
                    ValidTo = request.ValidTo,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                _context.ResellerPricingOverrides.Add(newOverride);
                await _context.SaveChangesAsync();

                return CreatedAtAction(nameof(GetPricing), null, new PricingOverrideItem(
                    Id: newOverride.Id,
                    ResellerId: newOverride.ResellerId,
                    DiscountPercent: newOverride.DiscountPercent,
                    FixedPrice: newOverride.FixedPrice,
                    Notes: newOverride.Notes,
                    ValidFrom: newOverride.ValidFrom,
                    ValidTo: newOverride.ValidTo,
                    IsActive: true
                ));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin SetResellerOverride failed");
                return StatusCode(500, new ErrorResponse("Failed to set reseller override."));
            }
        }

        [HttpDelete("pricing/reseller-override/{overrideId:guid}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<IActionResult> DeleteResellerOverride(Guid overrideId)
        {
            try
            {
                var o = await _context.ResellerPricingOverrides.FindAsync(overrideId);
                if (o is null) return NotFound(new ErrorResponse("Override not found."));

                o.IsActive = false;
                o.UpdatedAt = DateTimeOffset.UtcNow;
                await _context.SaveChangesAsync();
                return NoContent();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SuperAdmin DeleteResellerOverride {Id} failed", overrideId);
                return StatusCode(500, new ErrorResponse("Failed to delete override."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // PRIVATE HELPERS
        // ══════════════════════════════════════════════════════════════════════════

        private static List<string> ParseJsonArray(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json)
                       ?? new List<string>();
            }
            catch { return new(); }
        }

        private static bool ContainsFeature(List<string> includes, string keyword)
            => includes.Any(i => i.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        private Guid? GetCurrentUserId()
        {
            var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User.FindFirst("sub")?.Value;
            return Guid.TryParse(claim, out var id) ? id : null;
        }
    }

}
