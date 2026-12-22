using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using LPCS.LicenseService.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace LPCS.LicenseService.Controllers
{
    // ══════════════════════════════════════════════════════════════════════════════
    // PRODUCT MAPPING CONFIGURATION — /api/catalog
    //
    // Manages the three-tier catalog used by the License Optimization Engine:
    //   Component → Bundle → Suite
    //
    // Changes from previous version:
    //   G-01: Bundle includes validation wired through service layer
    //   G-03: Audit fields (created_by/updated_by) passed from controller
    //   G-05: POST /api/catalog/validate-engine endpoint added
    //   UserType + Purchasable: component create/update now support these fields
    //
    // Access:
    //   GET  → ResellerOrAbove
    //   Write (POST/PUT/PATCH/DELETE) → CanManagePricing (SuperAdmin only)
    // ══════════════════════════════════════════════════════════════════════════════

    [ApiController]
    [Route("api/catalog")]
    public class ProductMappingController : ControllerBase
    {
        private readonly IProductMappingService _service;
        private readonly ILicenseCatalogSeeder _seeder;
        private readonly LicenseDbContext _context;
        private readonly ILogger<ProductMappingController> _logger;

        public ProductMappingController(
            IProductMappingService service,
            ILicenseCatalogSeeder seeder,
            LicenseDbContext context,
            ILogger<ProductMappingController> logger)
        {
            _service = service;
            _seeder = seeder;
            _context = context;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SECTION 1 — COMPONENTS
        // ══════════════════════════════════════════════════════════════════════════

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("components")]
        [ProducesResponseType(typeof(CatalogPageResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<CatalogPageResponse>> GetComponents(
            [FromQuery] bool? purchasable = null,
            [FromQuery] string? skuType = null,
            [FromQuery] string? search = null,
            [FromQuery] bool? isActive = true,
            [FromQuery] int page = 1,
            [FromQuery] int limit = 100)
        {
            var (items, total) = await _service.GetComponentsAsync(
                purchasable, skuType, search, isActive, page, limit);
            return Ok(new CatalogPageResponse(total, page, limit, items.Select(MapToDto).ToList()));
        }

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("components/{skuId}")]
        [ProducesResponseType(typeof(CatalogItemDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<CatalogItemDto>> GetComponent(string skuId)
        {
            var item = await _service.GetBySkuIdAsync(skuId);
            if (item is null) return NotFound(new ErrorResponse($"Component '{skuId}' not found."));
            return Ok(MapToDto(item));
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("components")]
        [ProducesResponseType(typeof(CatalogItemDto), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
        public async Task<ActionResult<CatalogItemDto>> CreateComponent(
            [FromBody] CreateComponentRequest request)
        {
            try
            {
                var item = await _service.CreateComponentAsync(request, GetCurrentUserId());
                return CreatedAtAction(nameof(GetComponent), new { skuId = item.SkuId }, MapToDto(item));
            }
            catch (InvalidOperationException ex) { return Conflict(new ErrorResponse(ex.Message)); }
            catch (ArgumentException ex) { return BadRequest(new ErrorResponse(ex.Message)); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPut("components/{skuId}")]
        [ProducesResponseType(typeof(CatalogItemDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<CatalogItemDto>> UpdateComponent(
            string skuId, [FromBody] UpdateComponentRequest request)
        {
            try
            {
                var item = await _service.UpdateComponentAsync(skuId, request, GetCurrentUserId());
                return Ok(MapToDto(item));
            }
            catch (KeyNotFoundException) { return NotFound(new ErrorResponse($"Component '{skuId}' not found.")); }
            catch (ArgumentException ex) { return BadRequest(new ErrorResponse(ex.Message)); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpDelete("components/{skuId}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
        public async Task<ActionResult> DeleteComponent(string skuId)
        {
            try
            {
                await _service.DeactivateAsync(skuId, GetCurrentUserId());
                return NoContent();
            }
            catch (KeyNotFoundException) { return NotFound(new ErrorResponse($"Component '{skuId}' not found.")); }
            catch (InvalidOperationException ex) { return Conflict(new ErrorResponse(ex.Message)); }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SECTION 2 — LICENSES / BUNDLES
        // ══════════════════════════════════════════════════════════════════════════

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("licenses")]
        [ProducesResponseType(typeof(CatalogPageResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<CatalogPageResponse>> GetLicenses(
            [FromQuery] string? skuType = null,
            [FromQuery] string? tier = null,
            [FromQuery] string? userType = null,
            [FromQuery] string? search = null,
            [FromQuery] bool? isActive = true,
            [FromQuery] int page = 1,
            [FromQuery] int limit = 50)
        {
            var (items, total) = await _service.GetLicensesAsync(
                skuType, tier, userType, search, isActive, page, limit);
            return Ok(new CatalogPageResponse(total, page, limit, items.Select(MapToDto).ToList()));
        }

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("licenses/{skuId}")]
        [ProducesResponseType(typeof(LicenseDetailDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<LicenseDetailDto>> GetLicense(string skuId)
        {
            var item = await _service.GetBySkuIdAsync(skuId);
            if (item is null) return NotFound(new ErrorResponse($"License '{skuId}' not found."));
            return Ok(await BuildLicenseDetailAsync(item));
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("licenses")]
        [ProducesResponseType(typeof(LicenseDetailDto), StatusCodes.Status201Created)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
        public async Task<ActionResult<LicenseDetailDto>> CreateLicense(
            [FromBody] CreateLicenseRequest request)
        {
            try
            {
                var item = await _service.CreateLicenseAsync(request, GetCurrentUserId());
                return CreatedAtAction(nameof(GetLicense), new { skuId = item.SkuId },
                    await BuildLicenseDetailAsync(item));
            }
            catch (InvalidOperationException ex) { return Conflict(new ErrorResponse(ex.Message)); }
            catch (ArgumentException ex) { return BadRequest(new ErrorResponse(ex.Message)); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPut("licenses/{skuId}")]
        [ProducesResponseType(typeof(LicenseDetailDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<LicenseDetailDto>> UpdateLicense(
            string skuId, [FromBody] UpdateLicenseRequest request)
        {
            try
            {
                var item = await _service.UpdateLicenseAsync(skuId, request, GetCurrentUserId());
                return Ok(await BuildLicenseDetailAsync(item));
            }
            catch (KeyNotFoundException) { return NotFound(new ErrorResponse($"License '{skuId}' not found.")); }
            catch (ArgumentException ex) { return BadRequest(new ErrorResponse(ex.Message)); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPatch("licenses/{skuId}/includes")]
        [ProducesResponseType(typeof(LicenseDetailDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<LicenseDetailDto>> AddIncludes(
            string skuId, [FromBody] ModifyIncludesRequest request)
        {
            try
            {
                var item = await _service.AddIncludesAsync(skuId, request.SkuIds, GetCurrentUserId());
                return Ok(await BuildLicenseDetailAsync(item));
            }
            catch (KeyNotFoundException) { return NotFound(new ErrorResponse($"License '{skuId}' not found.")); }
            catch (ArgumentException ex) { return BadRequest(new ErrorResponse(ex.Message)); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPatch("licenses/{skuId}/includes/remove")]
        [ProducesResponseType(typeof(LicenseDetailDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<LicenseDetailDto>> RemoveIncludes(
            string skuId, [FromBody] ModifyIncludesRequest request)
        {
            try
            {
                var item = await _service.RemoveIncludesAsync(skuId, request.SkuIds, GetCurrentUserId());
                return Ok(await BuildLicenseDetailAsync(item));
            }
            catch (KeyNotFoundException) { return NotFound(new ErrorResponse($"License '{skuId}' not found.")); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpDelete("licenses/{skuId}")]
        [ProducesResponseType(StatusCodes.Status204NoContent)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
        public async Task<ActionResult> DeleteLicense(string skuId)
        {
            try { await _service.DeactivateAsync(skuId, GetCurrentUserId()); return NoContent(); }
            catch (KeyNotFoundException) { return NotFound(new ErrorResponse($"License '{skuId}' not found.")); }
            catch (InvalidOperationException ex) { return Conflict(new ErrorResponse(ex.Message)); }
        }

        // ══════════════════════════════════════════════════════════════════════════
        // SECTION 3 — SUITES
        // Delegate to license endpoints (same entity, SkuType = Suite)
        // ══════════════════════════════════════════════════════════════════════════

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("suites")]
        public async Task<ActionResult<CatalogPageResponse>> GetSuites(
            [FromQuery] string? skuType = null, [FromQuery] string? tier = null,
            [FromQuery] string? search = null, [FromQuery] bool? isActive = true,
            [FromQuery] int page = 1, [FromQuery] int limit = 50)
        {
            var (items, total) = await _service.GetSuitesAsync(skuType, tier, search, isActive, page, limit);
            return Ok(new CatalogPageResponse(total, page, limit, items.Select(MapToDto).ToList()));
        }

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("suites/{skuId}")]
        public async Task<ActionResult<LicenseDetailDto>> GetSuite(string skuId)
            => await GetLicense(skuId);

        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("suites")]
        public async Task<ActionResult<LicenseDetailDto>> CreateSuite(
            [FromBody] CreateLicenseRequest request)
        {
            if (request.SkuType is not ("Suite" or "Bundle"))
                return BadRequest(new ErrorResponse("SkuType must be 'Suite' or 'Bundle' for suite entries."));
            return await CreateLicense(request);
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPut("suites/{skuId}")]
        public Task<ActionResult<LicenseDetailDto>> UpdateSuite(
            string skuId, [FromBody] UpdateLicenseRequest request)
            => UpdateLicense(skuId, request);

        [Authorize(Policy = "CanManagePricing")]
        [HttpPatch("suites/{skuId}/includes")]
        public Task<ActionResult<LicenseDetailDto>> AddSuiteIncludes(
            string skuId, [FromBody] ModifyIncludesRequest request)
            => AddIncludes(skuId, request);

        [Authorize(Policy = "CanManagePricing")]
        [HttpPatch("suites/{skuId}/includes/remove")]
        public Task<ActionResult<LicenseDetailDto>> RemoveSuiteIncludes(
            string skuId, [FromBody] ModifyIncludesRequest request)
            => RemoveIncludes(skuId, request);

        [Authorize(Policy = "CanManagePricing")]
        [HttpDelete("suites/{skuId}")]
        public Task<ActionResult> DeleteSuite(string skuId)
            => DeleteLicense(skuId);

        // ══════════════════════════════════════════════════════════════════════════
        // SECTION 4 — CATALOG UTILITIES
        // ══════════════════════════════════════════════════════════════════════════

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("search")]
        [ProducesResponseType(typeof(List<CatalogItemDto>), StatusCodes.Status200OK)]
        public async Task<ActionResult<List<CatalogItemDto>>> Search(
            [FromQuery] string q,
            [FromQuery] bool? isActive = true,
            [FromQuery] bool? purchasable = null,
            [FromQuery] int limit = 20)
        {
            if (string.IsNullOrWhiteSpace(q))
                return BadRequest(new ErrorResponse("Query parameter 'q' is required."));

            var items = await _service.SearchAsync(q, isActive, purchasable, limit);
            return Ok(items.Select(MapToDto).ToList());
        }

        [Authorize(Policy = "ResellerOrAbove")]
        [HttpGet("resolve/{skuId}")]
        [ProducesResponseType(typeof(ResolveTreeDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<ResolveTreeDto>> ResolveTree(string skuId)
        {
            try
            {
                var allItems = await _context.LicenseComponentMaps.AsNoTracking().ToListAsync();
                var root = allItems.FirstOrDefault(c => c.SkuId == skuId);
                if (root is null) return NotFound(new ErrorResponse($"'{skuId}' not found."));

                var resolver = new CatalogResolver(allItems);
                var byId = allItems.ToDictionary(x => x.SkuId);
                var direct = ParseJsonArray(root.IncludesJson)
                    .Select(id => byId.TryGetValue(id, out var s)
                        ? new SkuRef(id, s.ProductName, s.SkuType)
                        : new SkuRef(id, id, "Unknown"))
                    .ToList();
                var transitive = resolver.GetAllIncludes(skuId).OrderBy(x => x)
                    .Select(id => byId.TryGetValue(id, out var s)
                        ? new SkuRef(id, s.ProductName, s.SkuType)
                        : new SkuRef(id, id, "Unknown"))
                    .ToList();

                return Ok(new ResolveTreeDto(skuId, root.ProductName, root.SkuType, direct, transitive));
            }
            catch (KeyNotFoundException ex) { return NotFound(new ErrorResponse(ex.Message)); }
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("validate-includes")]
        [ProducesResponseType(typeof(ValidateIncludesResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<ValidateIncludesResponse>> ValidateIncludes(
            [FromBody] ValidateIncludesRequest request)
        {
            var result = await _service.ValidateIncludesAsync(request.SkuId, request.Includes);
            return Ok(result);
        }

        // ── G-05: Validate Engine IDs ─────────────────────────────────────────────

        /// <summary>
        /// Cross-checks all active component SkuIds in the catalog against the canonical
        /// IDs used by the optimization engine (AddOrganizationComponents, ApplySecurityAddOns,
        /// TierClampRules, RequiredComponentBuilder).
        ///
        /// Run this after any catalog changes or OptimizationEngine code changes to
        /// verify that component SkuIds are aligned. A mismatch causes the engine to
        /// silently not cover a component in the BitSet — leading to wrong recommendations.
        ///
        /// POST /api/catalog/validate-engine
        /// </summary>
        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("validate-engine")]
        [ProducesResponseType(typeof(ValidateEngineResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<ValidateEngineResponse>> ValidateEngine()
        {
            var result = await _service.ValidateEngineAsync();
            _logger.LogInformation(
                "Engine validation run — {Total} components, {Matched} matched, {Issues} issues",
                result.TotalComponents, result.MatchedComponents, result.UnrecognisedCount);
            return Ok(result);
        }

        [Authorize(Policy = "CanManagePricing")]
        [HttpPost("seed")]
        [ProducesResponseType(typeof(CatalogSeedResponse), StatusCodes.Status200OK)]
        public async Task<ActionResult<CatalogSeedResponse>> SeedCatalog(
            [FromQuery] bool force = false)
        {
            var (alreadySeeded, count, message) = await _seeder.SeedCatalogAsync(force);
            return Ok(new CatalogSeedResponse(alreadySeeded, count, message));
        }

        // ── Private helpers ───────────────────────────────────────────────────────

        private async Task<LicenseDetailDto> BuildLicenseDetailAsync(LicenseComponentMap item)
        {
            var all = await _context.LicenseComponentMaps.AsNoTracking().ToListAsync();
            var resolver = new CatalogResolver(all);
            var trans = resolver.GetAllIncludes(item.SkuId).OrderBy(x => x).ToList();
            var direct = ParseJsonArray(item.IncludesJson);
            return new LicenseDetailDto(MapToDto(item), direct, trans);
        }

        private static CatalogItemDto MapToDto(LicenseComponentMap c) => new(
            c.Id, c.SkuId, c.ProductName, c.SkuType, c.Tier,
            c.UserType, c.MaxQty, c.Purchasable,
            ParseJsonArray(c.AliasesJson),
            ParseJsonArray(c.IncludesJson),
            ParseRequiresJson(c.RequiresJson),  // was: ParseJsonArray(c.RequiresJson)
            c.ErpCommercial, c.ErpCharity,
            c.IsActive, c.SortOrder,
            c.CreatedBy, c.UpdatedBy,    // G-03: audit fields in DTO
            c.CreatedAt, c.UpdatedAt
        );

        private static List<string> ParseJsonArray(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
            catch { return new(); }
        }

        private static RequiresRule? ParseRequiresJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonSerializer.Deserialize<RequiresRule>(json); }
            catch { return null; }
        }

        private Guid GetCurrentUserId()
        {
            var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User.FindFirst("sub")?.Value;
            return Guid.TryParse(claim, out var id) ? id : Guid.Empty;
        }
    }
}
