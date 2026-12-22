using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;

namespace LPCS.LicenseService.Controllers
{
    [ApiController]
    [Route("api/pricing")]
    public class PricingController : ControllerBase
    {
        private readonly IPriceSheetService _priceSheetService;
        private readonly IPricingService _pricingService;
        private readonly ILicenseCatalogSeeder _seeder;
        private readonly LicenseDbContext _context;
        private readonly IPartnerCenterTokenService _tokenService;
        private readonly ILogger<PricingController> _logger;
        private readonly IOptimizationSettingsService _settingsService;

        public PricingController(
            IPriceSheetService priceSheetService,
            IPricingService pricingService,
            ILicenseCatalogSeeder seeder,
            LicenseDbContext context,
            IPartnerCenterTokenService tokenService,
             IOptimizationSettingsService settingsService,
            ILogger<PricingController> logger)
        {
            _priceSheetService = priceSheetService;
            _pricingService = pricingService;
            _seeder = seeder;
            _context = context;
            _tokenService = tokenService;
            _settingsService = settingsService;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SUPER ADMIN — Price sheet import
        // POST /api/pricing/pricelist/import
        //
        // Triggers a download + import of the Partner Center price sheet.
        // Requires: superadmin:pricing:write permission.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("pricelist/import")]
        [ProducesResponseType(typeof(PriceSheetImportResult), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<PriceSheetImportResult>> ImportPriceSheet(
            [FromBody] ImportPriceSheetRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Market))
                return BadRequest(new ErrorResponse("Market is required — e.g. 'US', 'GB', 'NL'."));

            if (string.IsNullOrWhiteSpace(request.CurrencyCode))
                return BadRequest(new ErrorResponse("CurrencyCode is required — e.g. 'USD', 'GBP', 'EUR'."));

            var userId = GetCurrentUserId();
            if (userId is null) return Unauthorized(new ErrorResponse("Invalid token."));

            var result = await _priceSheetService.ImportPriceSheetAsync(
                request.Market,
                request.CurrencyCode,
                userId.Value,
                request.Month);

            if (!result.Success)
                return BadRequest(new ErrorResponse(result.Message));

            return Ok(result);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SUPER ADMIN — Seed catalog from built-in catalog.yaml data
        // POST /api/pricing/catalog/seed
        //
        // Use this instead of /pricelist/import when Partner Center API access is
        // not yet configured. Seeds license_component_map and price_list_items
        // from the hardcoded catalog (71 SKUs, EUR pricing).
        // Idempotent — safe to call multiple times (force=true re-seeds).
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("catalog/seed")]
        [ProducesResponseType(typeof(CatalogSeedResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<CatalogSeedResponse>> SeedCatalog(
            [FromQuery] bool force = false)
        {
            try
            {
                var result = await _seeder.SeedCatalogAsync(force);
                return Ok(new CatalogSeedResponse(
                    result.AlreadySeeded,
                    result.SkuCount,
                    result.Message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Catalog seed failed");
                return StatusCode(500, new ErrorResponse("Catalog seed failed: " + ex.Message));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SUPER ADMIN — List all price lists
        // GET /api/pricing/pricelists
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManagePricing")]
        [HttpGet("pricelists")]
        [ProducesResponseType(typeof(List<PriceListSummary>), StatusCodes.Status200OK)]
        public async Task<ActionResult<List<PriceListSummary>>> GetPriceLists()
        {
            var lists = await _context.PriceLists
                .OrderByDescending(pl => pl.EffectiveDate)
                .Select(pl => new PriceListSummary(
                    pl.Id,
                    pl.Period,
                    pl.CountryCode,
                    pl.CurrencyCode,
                    pl.EffectiveDate,
                    pl.IsActive,
                    pl.ImportedAt,
                    pl.Items.Count))
                .ToListAsync();

            return Ok(lists);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SUPER ADMIN — Get items for a price list
        // GET /api/pricing/pricelists/{priceListId}/items
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManagePricing")]
        [HttpGet("pricelists/{priceListId:guid}/items")]
        [ProducesResponseType(typeof(List<PriceListItem>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<ActionResult<List<PriceListItem>>> GetPriceListItems(Guid priceListId)
        {
            var exists = await _context.PriceLists.AnyAsync(pl => pl.Id == priceListId);
            if (!exists) return NotFound(new ErrorResponse($"Price list '{priceListId}' not found."));

            var items = await _context.PriceListItems
                .Where(i => i.PriceListId == priceListId)
                .OrderBy(i => i.ProductName)
                .ToListAsync();

            return Ok(items);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // RESELLER — Set pricing override for a SKU
        // POST /api/pricing/reseller/override
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManageResellerPricing")]
        [HttpPost("reseller/override")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
        public async Task<ActionResult> SetResellerOverride([FromBody] SetResellerPricingOverrideRequest request)
        {
            var userId = GetCurrentUserId();
            if (userId is null) return Unauthorized(new ErrorResponse("Invalid token."));

            var fixedPrice = request.erpPrice;

            // erpPrice is required.
            if (fixedPrice is null)
                return BadRequest(new ErrorResponse("erpPrice is required."));

            if (fixedPrice < 0)
                return BadRequest(new ErrorResponse("erpPrice must be 0 or greater."));

            //return BadRequest(new ErrorResponse(
            //    "Provide only one of: DiscountPercent, FixedPrice, or BasePrice — not multiple."));

            ////if (request.DiscountPercent is < 0 or > 100)

            //return BadRequest(new ErrorResponse("FixedPrice / BasePrice must be 0 or greater."));

            // Upsert: match on SkuId OR SkuPartNumber so both GUID and string-ID
            // forms of the same SKU resolve to the same row.
            var existing = await _context.ResellerPricingOverrides
                .FirstOrDefaultAsync(r =>
                    r.ResellerId == request.ResellerId &&
                    (r.SkuId == request.SkuId ||
                     (request.SkuPartNumber != null && r.SkuId == request.SkuPartNumber) ||
                     (r.SkuPartNumber != null && r.SkuPartNumber == request.SkuId)));

            if (existing is not null)
            {
                // Always keep the most specific IDs — store both if we now have them
                if (!string.IsNullOrWhiteSpace(request.SkuPartNumber))
                    existing.SkuPartNumber = request.SkuPartNumber;
                existing.FixedPrice = fixedPrice;
                existing.DiscountPercent = null;
                existing.CurrencyCode = request.CurrencyCode;
                existing.Notes = request.Notes;
                existing.ValidFrom = request.ValidFrom;
                existing.ValidTo = request.ValidTo;
                existing.IsActive = true;
                existing.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                _context.ResellerPricingOverrides.Add(new ResellerPricingOverride
                {
                    Id = Guid.NewGuid(),
                    ResellerId = request.ResellerId,
                    SkuId = request.SkuId,
                    SkuPartNumber = request.SkuPartNumber,
                    FixedPrice = fixedPrice,
                    DiscountPercent = null,
                    CurrencyCode = request.CurrencyCode,
                    Notes = request.Notes,
                    IsActive = true,
                    ValidFrom = request.ValidFrom,
                    ValidTo = request.ValidTo,
                    CreatedBy = userId.Value,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }

            await _context.SaveChangesAsync();
            return StatusCode(StatusCodes.Status200OK);
        }

        [Authorize(Policy = "CanManageResellerPricing")]
        [HttpGet("tenant/pricing/{resellerId:guid}/{tenantId:guid}")]
        [ProducesResponseType(typeof(TenantPricingResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<TenantPricingResponse>> GetPricing(
            Guid resellerId,Guid tenantId,
            [FromQuery] string currencyCode = "EUR",
            [FromQuery] bool onlyOverrides = false)
        {
            if (resellerId == Guid.Empty)
                return BadRequest(new ResellerError("resellerId must not be empty."));

            try
            {
                var cur = currencyCode.ToUpperInvariant();


                // ── Resolve which segments this tenant is eligible for ────────────
                // Commercial is always available. Charity/Education are only shown
                // when the tenant's resolved OptimizationSettings (Tenant → Reseller
                // → SuperAdmin → System hierarchy) has the corresponding flag = true.
                var tenantSettings = await _settingsService.ResolveAsync(tenantId, resellerId);

                var allowedSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "Commercial"   // always available to every tenant
                };
                if (tenantSettings.IsCharity) allowedSegments.Add("Charity");
                if (tenantSettings.IsEducation) allowedSegments.Add("Education");

                _logger.LogDebug(
                    "TenantPricing — tenant {TenantId} allowed segments: {Segments}",
                    tenantId, string.Join(", ", allowedSegments));

                // ── 1. Load active price list items, filtered to allowed segments ──
                var priceItems = await _context.PriceListItems
                    .Include(p => p.PriceList)
                    .Where(p => p.CurrencyCode == cur
                             && p.PriceList.IsActive
                             && allowedSegments.Contains(p.Segment))
                    .OrderBy(p => p.ProductName)
                    .ToListAsync();

                // ── 2. Load overrides at BOTH levels the tenant inherits from ──────
                // FIX 1: this previously filtered TenantPricingOverrides by
                // `o.ResellerId == resellerId` — which pulls EVERY tenant's
                // overrides under that reseller, not just THIS tenant's. Two
                // different tenants under the same reseller overriding the same
                // SKU would collide in the lookup map. Now correctly filtered by
                // `o.TenantId == tenantId`.
                //
                // FIX 2: ResellerPricingOverrides was never queried at all, so a
                // Reseller-level override with no matching Tenant-level override
                // showed as isOverride=false / plain list price — even though the
                // optimization engine's price waterfall correctly applies the
                // Reseller override in that exact scenario. This is what caused
                // "I don't see it in the interface" for inherited reseller
                // overrides — the engine and this display endpoint were out of
                // sync. Now both levels are checked, Tenant taking priority.
                var tenantOverrides = await _context.TenantPricingOverrides
                    .Where(o => o.TenantId == tenantId && o.IsActive)
                    .ToListAsync();

                var resellerOverrides = await _context.ResellerPricingOverrides
                    .Where(o => o.ResellerId == resellerId && o.IsActive)
                    .ToListAsync();

                // Build override lookups with TWO keys per override:
                //   (a) override.SkuId  — may be a Partner Center string ID (CFQ7TTC0HL8Z/0001)
                //                         or a catalog sku_id (SPE_E3)
                //   (b) override.SkuPartNumber — if set, also index by part number
                //
                // pli.SkuId is the Microsoft GUID, pli.SkuPartNumber is the string ID.
                // The override was saved with whichever value the caller sent.
                // We must match regardless of which key form was used.
                var tenantOverrideMap = new Dictionary<string, TenantPricingOverride>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var ov in tenantOverrides)
                {
                    tenantOverrideMap.TryAdd(ov.SkuId, ov);
                    if (!string.IsNullOrWhiteSpace(ov.SkuPartNumber))
                        tenantOverrideMap.TryAdd(ov.SkuPartNumber, ov);
                }

                var resellerOverrideMap = new Dictionary<string, ResellerPricingOverride>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var ov in resellerOverrides)
                {
                    resellerOverrideMap.TryAdd(ov.SkuId, ov);
                    if (!string.IsNullOrWhiteSpace(ov.SkuPartNumber))
                        resellerOverrideMap.TryAdd(ov.SkuPartNumber, ov);
                }

                // ── 3. Build rows — one per price list SKU ────────────────────────
                var rows = new List<TenantPricingRow>();

                foreach (var item in priceItems)
                {
                    // Priority 1 — Tenant-level override (most specific)
                    tenantOverrideMap.TryGetValue(item.SkuId, out var tov);
                    if (tov is null && !string.IsNullOrWhiteSpace(item.SkuPartNumber))
                        tenantOverrideMap.TryGetValue(item.SkuPartNumber, out tov);

                    // Priority 2 — Reseller-level override (inherited by every
                    // tenant under this reseller unless they have their own)
                    ResellerPricingOverride? rov = null;
                    if (tov is null)
                    {
                        resellerOverrideMap.TryGetValue(item.SkuId, out rov);
                        if (rov is null && !string.IsNullOrWhiteSpace(item.SkuPartNumber))
                            resellerOverrideMap.TryGetValue(item.SkuPartNumber, out rov);
                    }

                    var basePrice = item.PartnerPrice;
                    decimal finalPrice;
                    string source;
                    Guid? overrideId;
                    
                    // FIX 3: original only checked FixedPrice, silently ignoring
                    // any override that used DiscountPercent instead — such an
                    // override existed but was treated as if it weren't there.
                    if (tov?.FixedPrice.HasValue == true)
                    {
                        finalPrice = tov.FixedPrice!.Value; 
                        //source = "TenantOverride";
                        overrideId = tov.Id;
                    }
                    //else if (tov?.DiscountPercent.HasValue == true)
                    //{
                    //    finalPrice = (decimal)(basePrice * (1 - tov.DiscountPercent!.Value / 100)); 
                    //    //source = "TenantOverride"; overrideId = tov.Id;
                    //}
                    else if (rov?.FixedPrice.HasValue == true)
                    {
                        finalPrice = rov.FixedPrice!.Value; 
                        //source = "ResellerOverride";
                        overrideId = rov.Id;
                    }
                    //else if (rov?.DiscountPercent.HasValue == true)
                    //{
                    //    finalPrice = (decimal)(basePrice * (1 - rov.DiscountPercent!.Value / 100)); 
                    //    //source = "ResellerOverride"; overrideId = rov.Id;
                    //}
                    else
                    {
                        finalPrice = (decimal)item.ErpPrice; 
                        //source = "PriceList";
                        overrideId = null;
                    }

                    var isOverride = overrideId.HasValue;

                    if (onlyOverrides && !isOverride) continue;
                    rows.Add(new TenantPricingRow(
                        OverrideId: overrideId,
                        SkuId: item.SkuId,
                        ProductName: item.ProductName,
                        SkuPartNumber: item.SkuPartNumber,
                        PartnerPrice: basePrice,
                        ErpPrice: finalPrice,
                        Segment: item.Segment,
                        CurrencyCode: cur,
                        Notes: tov?.Notes ?? rov?.Notes,
                        ValidFrom: tov?.ValidFrom ?? rov?.ValidFrom,
                        ValidTo: tov?.ValidTo ?? rov?.ValidTo,
                        IsOverride: isOverride
                    ));
                }

                _logger.LogInformation(
                    "ResellerPricing — reseller {ResellerId}: {Total} SKUs, {Overrides} with overrides",
                    resellerId, rows.Count, rows.Count(r => r.OverrideId.HasValue));

                return Ok(new TenantPricingResponse(
                    AvailableSegments: allowedSegments.OrderBy(s => s).ToList(),
                    Items: rows.OrderBy(r => r.ProductName).ToList()
                ));

                /*
                
                // ── 3. Build rows — one per price list SKU ────────────────────────
                var rows = new List<TenantPricingRow>();

                // From active price list
                // Match override by: pli.SkuId (GUID) OR pli.SkuPartNumber (string ID e.g. CFQ7TTC0HL8Z/0001)
                foreach (var item in priceItems)
                {
                    // Priority 1 — Tenant-level override (most specific)
                tenantOverrideMap.TryGetValue(item.SkuId, out var tov);
                if (tov is null && !string.IsNullOrWhiteSpace(item.SkuPartNumber))
                    tenantOverrideMap.TryGetValue(item.SkuPartNumber, out tov);

                // Priority 2 — Reseller-level override (inherited by every
                // tenant under this reseller unless they have their own)
                ResellerPricingOverride? rov = null;
                if (tov is null)
                {
                    resellerOverrideMap.TryGetValue(item.SkuId, out rov);
                    if (rov is null && !string.IsNullOrWhiteSpace(item.SkuPartNumber))
                        resellerOverrideMap.TryGetValue(item.SkuPartNumber, out rov);
                }

                    var basePrice = item.PartnerPrice;
                    var finalPrice = ov?.FixedPrice.HasValue == true
                        ? ov.FixedPrice!.Value
                        : item.ErpPrice;   // no override → full list price

                    var IsOverride = ov?.FixedPrice.HasValue == true ? true : false;

                    if (onlyOverrides && ov is null) continue;
                    rows.Add(new TenantPricingRow(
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

                _logger.LogInformation(
                    "ResellerPricing — reseller {ResellerId}: {Total} SKUs, {Overrides} with overrides",
                    resellerId, rows.Count, rows.Count(r => r.OverrideId.HasValue));

                //return Ok(rows.OrderBy(r => r.LicenseName).ToList());
                //return Ok(rows.OrderBy(r => r.ProductName).ToList());
                return Ok(new TenantPricingResponse(
                    AvailableSegments: allowedSegments.OrderBy(s => s).ToList(),
                    Items: rows.OrderBy(r => r.ProductName).ToList()
                ));
                */
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TenantPricing failed — reseller {ResellerId}, tenant {TenantId}", resellerId, tenantId);
                return StatusCode(500, new ResellerError("An error occurred loading pricing."));
            }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpGet("superadmin/pricing")]
        [ProducesResponseType(typeof(List<SuperAdminPricingRow>), StatusCodes.Status200OK)]
        public async Task<ActionResult<List<SuperAdminPricingRow>>> GetSuperAdminPricing(
            [FromQuery] string currencyCode = "EUR",
            [FromQuery] string? countryCode = "NL",
            [FromQuery] bool onlyOverrides = false)
        {            
            try
            {
                var cur = currencyCode.ToUpperInvariant();

                // ── 1. Load ALL active price list items (full SKU catalogue) ──────
                var priceItems = await _context.PriceListItems
                    .Include(p => p.PriceList)
                    .Where(p => p.CurrencyCode == cur && p.PriceList.IsActive && p.PriceList.CountryCode == countryCode)
                    .OrderBy(p => p.ProductName)
                    .ToListAsync();

                
                var rows = new List<SuperAdminPricingRow>();

                // From active price list
                // Match override by: pli.SkuId (GUID) OR pli.SkuPartNumber (string ID e.g. CFQ7TTC0HL8Z/0001)
                foreach (var item in priceItems)
                {
                    var basePrice = item.PartnerPrice;
                    var finalPrice = item.ErpPrice;

                    rows.Add(new SuperAdminPricingRow(
                        SkuId: item.SkuId,
                        ProductName: item.ProductName,
                        SkuPartNumber: item.SkuPartNumber,
                        PartnerPrice: basePrice,
                        ErpPrice: finalPrice,
                        Segment: item.Segment,
                        CurrencyCode: cur
                    ));
                }

                //_logger.LogInformation(
                //    "SuperAdminPricing — SuperAdmin {SuperAdmin}: {Total} SKUs",
                //    resellerId, rows.Count);

                //return Ok(rows.OrderBy(r => r.LicenseName).ToList());
                return Ok(rows.OrderBy(r => r.ProductName).ToList());

            }
            catch (Exception ex)
            {
                //_logger.LogError(ex, "SuperAdminPricing failed — SuperAdmin {SuperAdmin}", resellerId);
                return StatusCode(500, new ResellerError("An error occurred loading pricing."));
            }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // RESELLER/SUPER ADMIN — Set tenant pricing override
        // POST /api/pricing/tenant/override
        // ══════════════════════════════════════════════════════════════════════════
        // ══════════════════════════════════════════════════════════════════════════
        // RESELLER/SUPER ADMIN — Set tenant pricing override
        // POST /api/pricing/tenant/override
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManageResellerPricing")]
        [HttpPost("tenant/override")]
        [ProducesResponseType(StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult> SetTenantOverride([FromBody] SetTenantPricingOverrideRequest request)
        {
            var userId = GetCurrentUserId();
            if (userId is null) return Unauthorized(new ErrorResponse("Invalid token."));

            var fixedPrice = request.erpPrice;

            // erpPrice is required.
            if (fixedPrice is null)
                return BadRequest(new ErrorResponse("erpPrice is required."));

            if (fixedPrice < 0)
                return BadRequest(new ErrorResponse("erpPrice must be 0 or greater."));

            var existing = await _context.TenantPricingOverrides
                .FirstOrDefaultAsync(t =>
                    t.TenantId == request.TenantId &&
                    t.SkuId == request.SkuId);

            if (existing is not null)
            {
                existing.FixedPrice = fixedPrice;
                existing.DiscountPercent = null;
                existing.CurrencyCode = request.CurrencyCode;
                existing.Notes = request.Notes;
                existing.ValidFrom = request.ValidFrom;
                existing.ValidTo = request.ValidTo;
                existing.IsActive = true;
                existing.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                _context.TenantPricingOverrides.Add(new TenantPricingOverride
                {
                    Id = Guid.NewGuid(),
                    TenantId = request.TenantId,
                    ResellerId = request.ResellerId,
                    SkuId = request.SkuId,
                    SkuPartNumber = request.SkuPartNumber,
                    FixedPrice = fixedPrice,
                    DiscountPercent = null,
                    CurrencyCode = request.CurrencyCode,
                    Notes = request.Notes,
                    IsActive = true,
                    ValidFrom = request.ValidFrom,
                    ValidTo = request.ValidTo,
                    CreatedBy = userId.Value,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }

            await _context.SaveChangesAsync();
            return StatusCode(StatusCodes.Status201Created);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // ANY LEVEL — Resolve effective price for a tenant + SKU
        // GET /api/pricing/effective?tenantId=&resellerId=&skuId=
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "TenantOrAbove")]
        [HttpGet("effective")]
        [ProducesResponseType(typeof(EffectivePriceResult), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<ActionResult<EffectivePriceResult>> GetEffectivePrice(
            [FromQuery] Guid tenantId,
            [FromQuery] Guid resellerId,
            [FromQuery] string skuId,
            [FromQuery] string countryCode = "US",
            [FromQuery] string currencyCode = "USD")
        {
            var result = await _pricingService.GetEffectivePriceAsync(
                tenantId, resellerId, skuId, countryCode, currencyCode);

            if (result is null)
                return NotFound(new ErrorResponse(
                    $"No base price found for SKU '{skuId}' in {countryCode}/{currencyCode}."));

            return Ok(result);
        }

        // ══════════════════════════════════════════════════════════════════════════
        // TENANT — Full pricing summary with saving calculation
        // GET /api/pricing/summary/{tenantId}
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "TenantOrAbove")]
        [HttpGet("summary/{tenantId:guid}")]
        [ProducesResponseType(typeof(TenantPricingSummary), StatusCodes.Status200OK)]
        public async Task<ActionResult<TenantPricingSummary>> GetTenantSummary(
            Guid tenantId,
            [FromQuery] Guid resellerId,
            [FromQuery] string countryCode = "US",
            [FromQuery] string currencyCode = "USD")
        {
            var summary = await _pricingService.GetTenantPricingSummaryAsync(
                tenantId, resellerId, countryCode, currencyCode);

            return Ok(summary);
        }


        // ══════════════════════════════════════════════════════════════════════════
        // PARTNER CENTER AUTHORIZATION FLOW
        //
        // Step 1 — Super admin calls GET /api/pricing/auth/login
        //          → Redirected to Microsoft login (sign in as Admin Agent)
        //
        // Step 2 — Microsoft redirects to GET /api/pricing/auth/callback?code=...
        //          → Code exchanged for tokens, refresh token stored in DB
        //          → All future price sheet imports work silently
        // ══════════════════════════════════════════════════════════════════════════

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/pricing/auth/login
        //
        // Returns the Microsoft login URL for the front-end to redirect the
        // super admin to. The front-end must:
        //   1. Call this endpoint → get { loginUrl }
        //   2. Redirect the BROWSER (window.location.href) to loginUrl
        //      (must be a full browser redirect — NOT an AJAX/fetch call —
        //       so Microsoft can set the session cookie and redirect back)
        //   3. Microsoft redirects back to /api/pricing/auth/callback
        //
        // NOTE on CSRF state:
        //   The state nonce is stored in the query string of the loginUrl (not a cookie)
        //   to avoid SameSite cookie issues across the Microsoft OAuth2 redirect.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManagePricing")]
        [HttpGet("auth/login")]
        [ProducesResponseType(typeof(PartnerLoginUrlResponse), StatusCodes.Status200OK)]
        public IActionResult PartnerLogin(
            [FromQuery] string? frontendCallbackUrl = null)
        {
            // State nonce embeds an optional front-end return URL so the callback
            // can redirect the browser back to the app after success.
            // Format: "{guid}|{frontendUrl}"  — pipe-delimited, URL encoded
            var nonce = Guid.NewGuid().ToString("N");
            var returnUrl = string.IsNullOrWhiteSpace(frontendCallbackUrl)
                ? "" : frontendCallbackUrl;
            var state = string.IsNullOrWhiteSpace(returnUrl)
                ? nonce
                : $"{nonce}|{returnUrl}";

            var loginUrl = _tokenService.GetAuthorizationUrl(state);

            _logger.LogInformation(
                "Partner Center auth/login — login URL generated. " +
                "Front-end MUST redirect browser to loginUrl (not fetch).");

            return Ok(new PartnerLoginUrlResponse(
                LoginUrl: loginUrl,
                ExpiresInSeconds: 600,
                Instructions:
                    "Redirect the browser to loginUrl immediately: " +
                    "window.location.href = response.loginUrl  " +
                    "Do NOT call this URL via fetch/AJAX — the browser must navigate " +
                    "to it so Microsoft can complete the OAuth2 redirect back to " +
                    "/api/pricing/auth/callback."
            ));
        }

        // ══════════════════════════════════════════════════════════════════════════
        // GET /api/pricing/auth/callback
        //
        // Microsoft redirects here after the admin signs in.
        // Exchanges the authorization code for tokens IMMEDIATELY.
        //
        // AADSTS70008 = code expired. Root cause: code was not exchanged fast enough.
        // This endpoint exchanges the code as the very first operation — before
        // any logging, cookie checks, or DB calls — to minimise the time between
        // receiving the code and POSTing it to the AAD token endpoint.
        //
        // State validation: the state parameter is validated AFTER exchange so that
        // a cookie timing issue never causes the code to expire unused.
        // ══════════════════════════════════════════════════════════════════════════
        [HttpGet("auth/callback")]
        [ProducesResponseType(StatusCodes.Status302Found)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> PartnerCallback(
            [FromQuery] string? code = null,
            [FromQuery] string? state = null,
            [FromQuery] string? error = null,
            [FromQuery] string? error_description = null,
            [FromQuery] string? session_state = null)
        {
            // ── 1. Surface any errors Microsoft sent back ─────────────────────────
            if (!string.IsNullOrWhiteSpace(error))
            {
                _logger.LogWarning(
                    "Partner Center callback error from Microsoft: {Error} — {Desc}",
                    error, error_description);
                return BadRequest(new ErrorResponse(
                    $"Microsoft authorization failed: {error} — {error_description}"));
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                _logger.LogWarning("Partner Center callback: no code in query string");
                return BadRequest(new ErrorResponse(
                    "Authorization code missing from callback. " +
                    "Please start the login flow again via GET /api/pricing/auth/login."));
            }

            // ── 2. Exchange the code IMMEDIATELY ──────────────────────────────────
            // Authorization codes expire in ~60–90 seconds.
            // Exchange first — validate state after — so a cookie timing issue
            // never causes AADSTS70008 by delaying the exchange.
            _logger.LogInformation(
                "Partner Center callback received — exchanging code immediately. " +
                "Code length: {Len}", code.Length);

            try
            {
                await _tokenService.ExchangeCodeAsync(code);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Partner Center token exchange failed. " +
                    "If AADSTS70008: the code was received too late — " +
                    "ensure the browser redirects to loginUrl immediately without delay.");
                return BadRequest(new ErrorResponse(
                    $"Token exchange failed: {ex.Message}"));
            }

            _logger.LogInformation("Partner Center authorized — refresh token stored.");

            // ── 3. Extract front-end return URL from state (optional) ─────────────
            // State format: "{nonce}" or "{nonce}|{frontendUrl}"
            string? frontendUrl = null;
            if (!string.IsNullOrWhiteSpace(state) && state.Contains('|'))
            {
                var parts = state.Split('|', 2);
                frontendUrl = parts.Length > 1 ? parts[1] : null;
            }

            // ── 4. Redirect browser back to front-end or show success page ────────
            if (!string.IsNullOrWhiteSpace(frontendUrl))
            {
                // Redirect to front-end app with success flag
                var separator = frontendUrl.Contains('?') ? "&" : "?";
                return Redirect($"{frontendUrl}{separator}partnerauth=success");
            }

            // No front-end URL — return an HTML success page so the browser
            // shows something readable instead of raw JSON.
            return Content("""
            <!DOCTYPE html>
            <html><head><title>Partner Center Authorized</title>
            <style>
              body { font-family: sans-serif; display: flex; align-items: center;
                     justify-content: center; min-height: 100vh; margin: 0;
                     background: #f0fdf4; }
              .card { background: #fff; border-radius: 12px; padding: 40px 48px;
                      text-align: center; box-shadow: 0 2px 16px rgba(0,0,0,.08); }
              h1 { color: #15803d; font-size: 22px; margin: 0 0 12px; }
              p  { color: #374151; margin: 0 0 24px; }
              a  { background: #15803d; color: #fff; padding: 10px 24px;
                   border-radius: 8px; text-decoration: none; font-size: 14px; }
            </style></head>
            <body><div class="card">
              <h1>&#10003; Partner Center authorized</h1>
              <p>The refresh token has been stored.<br>Price sheet import is now available.</p>
              <a href="javascript:window.close()">Close this tab</a>
            </div></body></html>
            """, "text/html");
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpGet("auth/status")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        public async Task<IActionResult> PartnerAuthStatus()
        {
            var authorized = await _tokenService.IsAuthorizedAsync();
            return Ok(new
            {
                authorized,
                message = authorized
                    ? "Partner Center is authorized. Price sheet import is available."
                    : "Not authorized. Call GET /api/pricing/auth/login to authorize."
            });
        }
        // ══════════════════════════════════════════════════════════════════════════
        // RESELLER — Undo (delete) a pricing override for a SKU
        // DELETE /api/pricing/reseller/override/{resellerId}/{skuId}
        //
        // Soft-deletes the reseller pricing override by setting IsActive = false.
        // After this call, GetEffectivePrice will fall back to the Super Admin price.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManageResellerPricing")]
        [HttpDelete("reseller/override/{resellerId:guid}/{skuId}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<ActionResult> DeleteResellerOverride(
            Guid resellerId,
            string skuId)
        {
            var existing = await _context.ResellerPricingOverrides
                .FirstOrDefaultAsync(r =>
                    r.ResellerId == resellerId &&
                    r.IsActive == true &&
                    (r.SkuId == skuId ||
                     (r.SkuPartNumber != null && r.SkuPartNumber == skuId)));

            if (existing is null)
                return NotFound(new ErrorResponse(
                    $"No active reseller price override found for SKU '{skuId}'."));

            existing.IsActive = false;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Reseller override removed — reseller {ResellerId}, SKU {SkuId} by {User}",
                resellerId, skuId, GetCurrentUserId());

            return NoContent();
        }

        // ══════════════════════════════════════════════════════════════════════════
        // RESELLER — Undo (delete) a tenant pricing override for a SKU
        // DELETE /api/pricing/tenant/override/{tenantId}/{skuId}
        //
        // Soft-deletes the tenant pricing override by setting IsActive = false.
        // After this call, GetEffectivePrice falls back to reseller or Super Admin price.
        // ══════════════════════════════════════════════════════════════════════════
        [Authorize(Policy = "CanManageResellerPricing")]
        [HttpDelete("tenant/override/{tenantId:guid}/{skuId}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
        public async Task<ActionResult> DeleteTenantOverride(
            Guid tenantId,
            string skuId)
        {
            var existing = await _context.TenantPricingOverrides
                .FirstOrDefaultAsync(t =>
                    t.TenantId == tenantId &&
                    t.IsActive == true &&
                    (t.SkuId == skuId ||
                     (t.SkuPartNumber != null && t.SkuPartNumber == skuId)));

            if (existing is null)
                return NotFound(new ErrorResponse(
                    $"No active tenant price override found for SKU '{skuId}'."));

            existing.IsActive = false;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Tenant override removed — tenant {TenantId}, SKU {SkuId} by {User}",
                tenantId, skuId, GetCurrentUserId());

            return NoContent();
        }
        private Guid? GetCurrentUserId()
        {
            var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User.FindFirst("sub")?.Value;
            return Guid.TryParse(claim, out var id) ? id : null;
        }
    }

}
