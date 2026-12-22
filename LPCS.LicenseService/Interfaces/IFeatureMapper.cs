namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 2 — FEATURE MAPPER
    //
    // Reads each user's UserActivityProfile (written by Step 1) and translates
    // it into a UserFeatureRequirement — a set of capability flags that express
    // what the user genuinely needs, independent of which SKU provides it.
    //
    // Feature flags:
    //   Email tier  — NeedsEmailKiosk | NeedsEmailPlan1 | NeedsEmailPlan2
    //   Collab      — NeedsTeams, NeedsSharePoint, NeedsOneDrive
    //   Desktop     — NeedsOfficeApps, NeedsWord, NeedsExcel, NeedsPowerPoint
    //   Advanced    — NeedsAdvancedAnalytics, NeedsAdvancedCompliance, NeedsAdvancedSecurity
    //   MinimumTier — summary tier derived from all flags
    //
    // MinimumTier mapping:
    //   No needs              → None
    //   F-type eligible       → F1 (email kiosk only) or F3 (email + collab)
    //   Collab only           → BusinessBasic or E1
    //   + Desktop Office Apps → BusinessStandard or E3
    //   + Advanced features   → BusinessPremium or E3/E5
    // ══════════════════════════════════════════════════════════════════════════════

    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 2 — FEATURE MAPPER
    //
    // Reads each user's UserActivityProfile and translates it into a
    // UserFeatureRequirement — capability flags expressing what the user
    // genuinely needs, independent of which SKU provides it.
    //
    // Feature flag sources:
    //   - Activity data  (profile.UsesExchange, UsesTeams, etc.)
    //   - sku_feature_map table (m365maps.com — what each plan actually includes)
    //
    // MinimumTier is derived by finding the cheapest plan in sku_feature_map
    // that satisfies all the user's feature requirements.
    //
    // Source: https://m365maps.com/matrix.htm (Aaron Dinnage, January 2026)
    // ══════════════════════════════════════════════════════════════════════════════

    public interface IFeatureMapper
    {
        Task<int> MapTenantFeaturesAsync(Guid tenantId, Guid resellerId);
    }
}
