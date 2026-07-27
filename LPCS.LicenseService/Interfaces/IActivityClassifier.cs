namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 1 — ACTIVITY CLASSIFIER
    //
    // PRIMARY activity signal — signInActivity.lastSuccessfulSignInDateTime
    //   Stored in tenant_users.last_sign_in_datetime via Graph /users?$select=signInActivity
    //   This is the definitive signal for whether a user is active:
    //   it reflects the last time the user authenticated, regardless of which
    //   app they used. Product activity dates (Exchange, Teams, OneDrive etc.)
    //   only tell us which app was used, not whether the user is genuinely active.
    //
    // SECONDARY signals — product-specific last activity dates
    //   Used only when last_sign_in_datetime is null (e.g. new users, guest accounts,
    //   or tenants that haven't synced signInActivity yet).
    //   Sources: user_app_activity, user_mailbox_usage, user_teams_activity,
    //            user_onedrive_usage
    //
    // Activity classification:
    //   Active   — last sign-in within ActiveThresholdDays  (default 30)
    //   Idle     — last sign-in within IdleThresholdDays    (default 90)
    //   Inactive — no sign-in within IdleThresholdDays, or never signed in
    //
    // Additional computed values:
    //   DaysSinceLastActivity  — integer days from best activity date to today
    //   Per-product flags      — UsesExchange, UsesTeams, UsesOneDrive, etc.
    //   MailboxSizeGb          — for Step 2 Exchange plan determination
    //   RequiredExchangePlan   — Kiosk | Plan1 | Plan2 (from mailbox size thresholds)
    //
    // Thresholds come from ResolvedOptimizationSettings (Tenant→Reseller→Platform).
    // ══════════════════════════════════════════════════════════════════════════════

    public interface IActivityClassifier
    {
        /// <param name="tenantType">
        /// Tenant type from AuthService: "charity" | "standard" | "enterprise" | "trial".
        /// Controls segment classification — charity tenants are eligible for nonprofit pricing.
        /// </param>
        Task<int> ClassifyTenantAsync(Guid tenantId, Guid resellerId, string tenantType = "standard");
    }

}
