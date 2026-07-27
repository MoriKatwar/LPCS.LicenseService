using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LPCS.LicenseService.Services
{
    public class PartnerCenterTokenService : IPartnerCenterTokenService
    {
        // AAD v2.0 endpoint — MUST use v2.0 (not v1.0) to get a refresh token
        // with the offline_access scope.
        private const string Authority = "https://login.microsoftonline.com";

        // Partner Center delegated scope (App ID: fa3d9a0c-3fb0-42cc-9193-47c7ecd2edbd)
        private const string PartnerScope = "https://api.partner.microsoft.com/user_impersonation";

        // offline_access is REQUIRED to receive a refresh token in the response.
        // Without it, Microsoft returns an access token only (expires in 1 hour
        // with no way to renew silently).
        private const string OfflineAccess = "offline_access";

        private readonly IConfiguration _config;
        private readonly IHttpClientFactory _http;
        private readonly LicenseDbContext _db;
        private readonly ILogger<PartnerCenterTokenService> _logger;

        // In-memory access token cache (avoids a token endpoint hit on every request)
        // Refresh token is always persisted in the DB — never stored in memory only.
        private string? _cachedAccessToken;
        private DateTimeOffset _tokenExpiry = DateTimeOffset.MinValue;
        private readonly SemaphoreSlim _lock = new(1, 1);

        public PartnerCenterTokenService(
            IConfiguration config,
            IHttpClientFactory http,
            LicenseDbContext db,
            ILogger<PartnerCenterTokenService> logger)
        {
            _config = config;
            _http = http;
            _db = db;
            _logger = logger;
        }

        // ── Get a valid access token ──────────────────────────────────────────────
        public async Task<string> GetPartnerCenterTokenAsync()
        {
            // Return cached access token if still valid (60-second safety buffer)
            if (_cachedAccessToken is not null &&
                DateTimeOffset.UtcNow < _tokenExpiry.AddSeconds(-60))
                return _cachedAccessToken;

            await _lock.WaitAsync();
            try
            {
                // Double-check after acquiring the lock (another thread may have refreshed)
                if (_cachedAccessToken is not null &&
                    DateTimeOffset.UtcNow < _tokenExpiry.AddSeconds(-60))
                    return _cachedAccessToken;

                return await RefreshAccessTokenAsync();
            }
            finally
            {
                _lock.Release();
            }
        }

        // ── Build the Microsoft login URL ────────────────────────────────────────
        public string GetAuthorizationUrl(string state)
        {
            var tenantId = RequireConfig("PartnerCenter:TenantId");
            var clientId = RequireConfig("PartnerCenter:ClientId");
            var redirectUri = RequireConfig("PartnerCenter:RedirectUri");

            // Log the exact redirect URI so operators can verify it matches Azure Portal.
            // Error AADSTS50011 means the URI below does not match Authentication → Redirect URIs
            // in the Azure Portal App Registration for ClientId above.
            _logger.LogInformation(
                "Partner Center /authorize request — " +
                "ClientId={ClientId} RedirectUri={RedirectUri} " +
                "TenantId={TenantId}. " +
                "IMPORTANT: RedirectUri must be registered EXACTLY in Azure Portal " +
                "AND must match PartnerCenter:RedirectUri in appsettings.",
                clientId, redirectUri, tenantId);

            // scope must include both user_impersonation AND offline_access
            var scope = Uri.EscapeDataString($"{PartnerScope} {OfflineAccess}");
            var uri = Uri.EscapeDataString(redirectUri);
            var st = Uri.EscapeDataString(state);

            // prompt=select_account forces the Admin Agent account picker —
            // prevents accidentally consenting with a non-Agent account
            return $"{Authority}/{tenantId}/oauth2/v2.0/authorize" +
                   $"?client_id={clientId}" +
                   $"&response_type=code" +
                   $"&redirect_uri={uri}" +
                   $"&scope={scope}" +
                   $"&state={st}" +
                   $"&prompt=select_account";
        }

        // ── Exchange auth code for tokens (callback handler) ────────────────────
        public async Task ExchangeCodeAsync(string code)
        {
            var tenantId = RequireConfig("PartnerCenter:TenantId");
            var clientId = RequireConfig("PartnerCenter:ClientId");
            var clientSecret = RequireConfig("PartnerCenter:ClientSecret");
            var redirectUri = RequireConfig("PartnerCenter:RedirectUri");

            // The redirect_uri sent to the token endpoint must exactly match what was
            // sent in the authorization request AND what is registered in Azure Portal.
            // If AADSTS50011 appears here, check appsettings PartnerCenter:RedirectUri
            // matches the Azure Portal App Registration → Authentication → Redirect URIs.
            _logger.LogInformation(
                "Partner Center token exchange — using redirect_uri={RedirectUri}",
                redirectUri);

            // ── Validate redirect_uri before posting ──────────────────────────────
            // AADSTS70008 / invalid_grant at exchange time means either:
            //   (a) the code expired (> 90s between /authorize and /token)
            //   (b) redirect_uri here does not match redirect_uri sent in /authorize
            //   (c) code was already used (authorization codes are single-use)
            //
            // The redirect_uri MUST be identical in both the /authorize request
            // (built in GetAuthorizationUrl) and the /token request (built here).
            // Both read from PartnerCenter:RedirectUri in appsettings — so they
            // will always match as long as appsettings hasn't changed between calls.
            _logger.LogInformation(
                "Partner Center ExchangeCode — " +
                "TenantId={TenantId} ClientId={ClientId} " +
                "RedirectUri={RedirectUri} CodeLength={CodeLen}",
                tenantId, clientId, redirectUri, code.Length);

            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,   // must exactly match /authorize request
                ["scope"] = $"{PartnerScope} {OfflineAccess}",
            };

            // ── POST to AAD — this is time-critical, do it before any other work ──
            // Authorization codes expire in ~90 seconds.
            // No DB reads, no config reloads, no awaits before this call.
            var result = await PostToTokenEndpointAsync(tenantId, form);

            // ── Code exchanged successfully — now do the slower work ──────────────
            if (string.IsNullOrWhiteSpace(result.RefreshToken))
                throw new InvalidOperationException(
                    "Token exchange succeeded but no refresh_token was returned. " +
                    "Verify: (1) offline_access scope is included in the request, " +
                    "(2) the App Registration is a Web platform (not Native/SPA), " +
                    "(3) the Admin Agent account has MFA enabled.");

            // Cache access token in memory first (zero latency)
            _cachedAccessToken = result.AccessToken;
            _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(result.ExpiresInSeconds);

            // Persist refresh token to DB (slightly slower — OK now that exchange succeeded)
            await PersistRefreshTokenAsync(result.RefreshToken);

            _logger.LogInformation(
                "Partner Center auth code exchanged successfully. " +
                "AccessToken cached until {Expiry}. RefreshToken persisted to DB.",
                _tokenExpiry);
        }

        // ── Check if authorized ───────────────────────────────────────────────────
        public async Task<bool> IsAuthorizedAsync()
        {
            var row = await _db.PartnerCenterTokens.FirstOrDefaultAsync();
            return row is not null && !string.IsNullOrWhiteSpace(row.RefreshToken);
        }

        // ── Silently refresh the access token using the stored refresh token ──────
        private async Task<string> RefreshAccessTokenAsync()
        {
            var row = await _db.PartnerCenterTokens.FirstOrDefaultAsync();

            if (row is null || string.IsNullOrWhiteSpace(row.RefreshToken))
                throw new PartnerCenterNotAuthorizedException();

            var tenantId = RequireConfig("PartnerCenter:TenantId");
            var clientId = RequireConfig("PartnerCenter:ClientId");
            var clientSecret = RequireConfig("PartnerCenter:ClientSecret");

            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["refresh_token"] = row.RefreshToken,
                ["scope"] = $"{PartnerScope} {OfflineAccess}",
            };

            TokenResult result;
            try
            {
                result = await PostToTokenEndpointAsync(tenantId, form);
            }
            catch (Exception ex) when (
                ex.Message.Contains("invalid_grant") ||   // refresh token expired/revoked
                ex.Message.Contains("AADSTS70008") ||   // refresh token expired
                ex.Message.Contains("AADSTS700082") ||   // refresh token expired
                ex.Message.Contains("AADSTS50173"))         // token revoked (password change etc.)
            {
                // Clear the stale refresh token so the UI shows "re-authorization needed"
                row.RefreshToken = string.Empty;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync();
                _cachedAccessToken = null;

                _logger.LogWarning(
                    "Partner Center refresh token expired or revoked — " +
                    "super admin must re-authorize via GET /api/pricing/auth/login");

                throw new PartnerCenterNotAuthorizedException();
            }

            // Microsoft issues a NEW refresh token on every refresh — rotate it
            if (!string.IsNullOrWhiteSpace(result.RefreshToken))
                await PersistRefreshTokenAsync(result.RefreshToken);

            _cachedAccessToken = result.AccessToken;
            _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(result.ExpiresInSeconds);

            _logger.LogInformation(
                "Partner Center token refreshed silently — expires {Expiry}", _tokenExpiry);

            return _cachedAccessToken;
        }

        // ── POST to AAD v2.0 token endpoint ──────────────────────────────────────
        private async Task<TokenResult> PostToTokenEndpointAsync(
            string tenantId,
            Dictionary<string, string> form)
        {
            var url = $"{Authority}/{tenantId}/oauth2/v2.0/token";
            var client = _http.CreateClient("PartnerCenterAuth");

            // Log exactly what we are sending so mismatches are visible in logs
            var grantType = form.GetValueOrDefault("grant_type", "?");
            var redirectUri = form.GetValueOrDefault("redirect_uri", "(none)");
            var scope = form.GetValueOrDefault("scope", "?");
            _logger.LogInformation(
                "AAD token POST — url={Url} grant_type={Grant} " +
                "redirect_uri={RedirectUri} scope={Scope}",
                url, grantType, redirectUri, scope);

            HttpResponseMessage response;
            try
            {
                response = await client.PostAsync(url, new FormUrlEncodedContent(form));
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"Network error reaching AAD token endpoint: {ex.Message}", ex);
            }

            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "AAD token endpoint returned HTTP {Status}. " +
                    "grant_type={Grant} redirect_uri={RedirectUri}. " +
                    "Full error: {Body}",
                    (int)response.StatusCode, grantType, redirectUri, body);
                throw new InvalidOperationException(
                    $"AAD token request failed ({(int)response.StatusCode}): {body}");
            }

            var parsed = JsonSerializer.Deserialize<AadTokenResponse>(body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (parsed is null || string.IsNullOrWhiteSpace(parsed.AccessToken))
                throw new InvalidOperationException(
                    "AAD returned an empty access_token. " +
                    "Check the App Registration permissions and consent.");

            // Parse expires_in from JsonElement — AAD v2.0 returns it as a number,
            // older endpoints returned it as a string. Handle both.
            var expiresInSeconds = parsed.ExpiresIn.ValueKind switch
            {
                JsonValueKind.Number => parsed.ExpiresIn.GetInt32(),
                JsonValueKind.String => int.TryParse(parsed.ExpiresIn.GetString(), out var s) ? s : 3600,
                _ => 3600
            };

            return new TokenResult(
                AccessToken: parsed.AccessToken,
                RefreshToken: parsed.RefreshToken,
                ExpiresInSeconds: expiresInSeconds
            );
        }

        // ── Persist refresh token to DB ───────────────────────────────────────────
        private async Task PersistRefreshTokenAsync(string refreshToken)
        {
            var row = await _db.PartnerCenterTokens.FirstOrDefaultAsync();
            if (row is null)
            {
                _db.PartnerCenterTokens.Add(new PartnerCenterToken
                {
                    Id = Guid.NewGuid(),
                    RefreshToken = refreshToken,
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            }
            else
            {
                row.RefreshToken = refreshToken;
                row.UpdatedAt = DateTimeOffset.UtcNow;
            }
            await _db.SaveChangesAsync();
        }

        private string RequireConfig(string key)
            => _config[key] ?? throw new InvalidOperationException(
                $"Required configuration key '{key}' is not set. " +
                "Add it to appsettings.json under the 'PartnerCenter' section.");

        // ── Internal response models ──────────────────────────────────────────────
        private sealed record AadTokenResponse(
            [property: JsonPropertyName("access_token")] string AccessToken,
            [property: JsonPropertyName("refresh_token")] string? RefreshToken,
            // AAD returns expires_in as a JSON number (int) in v2.0 responses.
            // Using JsonElement handles both int and string safely.
            [property: JsonPropertyName("expires_in")] JsonElement ExpiresIn
        );

        private sealed record TokenResult(
            string AccessToken,
            string? RefreshToken,
            int ExpiresInSeconds
        );
    }
}
