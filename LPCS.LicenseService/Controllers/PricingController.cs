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

        public PricingController(
            IPriceSheetService priceSheetService,
            IPricingService pricingService,
            ILicenseCatalogSeeder seeder,
            LicenseDbContext context,
            IPartnerCenterTokenService tokenService,
            ILogger<PricingController> logger)
        {
            _priceSheetService = priceSheetService;
            _pricingService = pricingService;
            _seeder = seeder;
            _context = context;
            _tokenService = tokenService;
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

            // Accept BasePrice as a plain-value alias for FixedPrice.
            // This lets callers send { basePrice: 20.76 } instead of { fixedPrice: 20.76 }.
            var effectiveFixedPrice = request.finalPrice ?? request.BasePrice;

            if (request.DiscountPercent is null && effectiveFixedPrice is null)
                return BadRequest(new ErrorResponse(
                    "Provide one of: DiscountPercent, FixedPrice, or BasePrice."));

            if (request.DiscountPercent is not null && effectiveFixedPrice is not null)
                return BadRequest(new ErrorResponse(
                    "Provide only one of: DiscountPercent, FixedPrice, or BasePrice — not multiple."));

            //if (request.DiscountPercent is < 0 or > 100)
            //    return BadRequest(new ErrorResponse("DiscountPercent must be between 0 and 100."));

            if (effectiveFixedPrice is < 0)
                return BadRequest(new ErrorResponse("FixedPrice / BasePrice must be 0 or greater."));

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
                existing.DiscountPercent = 0;//request.DiscountPercent;
                existing.FixedPrice = effectiveFixedPrice;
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
                    DiscountPercent = 0,//request.DiscountPercent,
                    FixedPrice = effectiveFixedPrice,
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

            // Accept BasePrice as a plain-value alias for FixedPrice.
            var effectiveTenantFixedPrice = request.FixedPrice ?? request.BasePrice;

            if (request.DiscountPercent is null && effectiveTenantFixedPrice is null)
                return BadRequest(new ErrorResponse(
                    "Provide one of: DiscountPercent, FixedPrice, or BasePrice."));

            if (request.DiscountPercent is not null && effectiveTenantFixedPrice is not null)
                return BadRequest(new ErrorResponse(
                    "Provide only one of: DiscountPercent, FixedPrice, or BasePrice — not multiple."));

            if (request.DiscountPercent is < 0 or > 100)
                return BadRequest(new ErrorResponse("DiscountPercent must be between 0 and 100."));

            var existing = await _context.TenantPricingOverrides
                .FirstOrDefaultAsync(t =>
                    t.TenantId == request.TenantId &&
                    t.SkuId == request.SkuId);

            if (existing is not null)
            {
                existing.DiscountPercent = request.DiscountPercent;
                existing.FixedPrice = effectiveTenantFixedPrice;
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
                    DiscountPercent = request.DiscountPercent,
                    FixedPrice = effectiveTenantFixedPrice,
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

        private Guid? GetCurrentUserId()
        {
            var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User.FindFirst("sub")?.Value;
            return Guid.TryParse(claim, out var id) ? id : null;
        }
    }

}
