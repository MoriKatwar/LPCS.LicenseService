namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // PARTNER CENTER TOKEN SERVICE — Secure App Model (App + User)
    //
    // ROOT CAUSE OF THE ERROR:
    //   The previous implementation used grant_type=client_credentials (app-only).
    //   The Partner Center price sheet API (updatedlicensebased) ONLY accepts
    //   App+User tokens where the signed-in user holds the "Admin Agent" role.
    //   App-only tokens are rejected with 401 invalid_grant / AADSTS65002.
    //
    // THE CORRECT FLOW (Microsoft Secure App Model):
    //   Step 1 — ONE TIME ONLY: Super admin visits GET /api/pricing/auth/login
    //            → Redirected to Microsoft login (must sign in as Admin Agent)
    //            → Microsoft redirects to GET /api/pricing/auth/callback?code=...
    //            → Code is exchanged for access_token + refresh_token
    //            → Refresh token stored in partner_center_tokens DB table
    //
    //   Step 2 — EVERY SUBSEQUENT CALL:
    //            → Use stored refresh_token to silently get a new access_token
    //            → Rotate the refresh_token on every use (Microsoft issues a new one)
    //            → Cache access_token in memory for up to 55 minutes
    //
    // AZURE APP REGISTRATION REQUIREMENTS:
    //   1. Platform type:     Web Application  (NOT "Mobile/Desktop")
    //   2. Redirect URI:      http://172.16.150.4:7003/api/pricing/auth/callback
    //   3. API Permission:    "Microsoft Partner Center" → "user_impersonation" (Delegated)
    //                         API ID: fa3d9a0c-3fb0-42cc-9193-47c7ecd2edbd
    //   4. Grant admin consent for the permission in Azure Portal
    //
    // APPSETTINGS REQUIRED:
    // {
    //   "PartnerCenter": {
    //     "TenantId":     "<AAD tenant ID of your CSP/partner organisation>",
    //     "ClientId":     "<App Registration Client ID>",
    //     "ClientSecret": "<App Registration Client Secret>",
    //     "RedirectUri":  "http://172.16.150.4:7003/api/pricing/auth/callback"
    //   }
    // }
    //
    // MFA NOTE:
    //   From April 1 2026, Partner Center enforces MFA on all App+User calls.
    //   The Admin Agent account used for consent MUST have MFA enabled.
    // ══════════════════════════════════════════════════════════════════════════════

    public interface IPartnerCenterTokenService
    {
        /// <summary>
        /// Returns a valid delegated access token for the Partner Center API.
        /// Silently refreshes using the stored refresh token.
        /// Throws PartnerCenterNotAuthorizedException if no refresh token is stored.
        /// </summary>
        Task<string> GetPartnerCenterTokenAsync();

        /// <summary>
        /// Returns the Microsoft login URL the super admin must visit once.
        /// The state parameter is a CSRF nonce — validate it in the callback.
        /// </summary>
        string GetAuthorizationUrl(string state);

        /// <summary>
        /// Exchanges the authorization code (received in the OAuth2 callback)
        /// for an access token and refresh token. Persists the refresh token.
        /// </summary>
        Task ExchangeCodeAsync(string code);

        /// <summary>True if a valid refresh token is stored and ready to use.</summary>
        Task<bool> IsAuthorizedAsync();
    }

    public class PartnerCenterNotAuthorizedException : Exception
    {
        public PartnerCenterNotAuthorizedException()
            : base("No Partner Center refresh token is stored. " +
                   "A super admin must complete the authorization flow. " +
                   "Call GET /api/pricing/auth/login to begin.")
        { }
    }

}
