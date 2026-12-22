using LPCS.LicenseService.Domain;

namespace LPCS.LicenseService.Services
{
    // ══════════════════════════════════════════════════════════════════════════════
    // REQUIRED COMPONENT BUILDER
    //
    // Translates a UserActivityProfile into a set of atomic catalog component IDs
    // that represent what the user genuinely needs.
    //
    // This replaces the boolean-flag approach (NeedsTeams, NeedsOfficeApps etc.)
    // with a direct component-ID approach that feeds into the BitSet solver.
    //
    // Component IDs match license_component_map.sku_id values from catalog.yaml.
    // Source: LicenseOptimizer.Core/Analytics/RequiredComponentBuilder.cs
    // ══════════════════════════════════════════════════════════════════════════════
    /*
    public static class RequiredComponentBuilder
    {
        public static HashSet<string> Build(UserActivityProfile profile)
        {
            var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // ── Exchange Online ───────────────────────────────────────────────────
            // RequiredExchangePlan is set by ActivityClassifier from mailbox size:
            //   < 1.8 GB  → Kiosk
            //   < 49 GB   → Plan1
            //   >= 49 GB  → Plan2
            var ex = Norm(profile.RequiredExchangePlan);
            if (ex is "kiosk") required.Add("ExOnline_Kiosk");
            else if (ex is "plan1" or "plan 1") required.Add("ExOnline_Plan1");
            else if (ex is "plan2" or "plan 2") required.Add("ExOnline_Plan2");
            else if (profile.UsesExchange) required.Add("ExOnline_Plan1"); // fallback: has Exchange but no plan determined

            // Archive: require ExOnline_Arch only if user currently has it
            // (TierClampRules will handle enforcement — we signal the intent here)
            if (profile.HasArchive && ex != "plan2" && ex != "plan 2")
                required.Add("ExOnline_Arch");

            // ── Teams ─────────────────────────────────────────────────────────────
            // Teams is Optional on all plans (not bundled).
            // MS_Teams_EEA = standard Teams add-on for EEA region.
            if (profile.UsesTeams)
                required.Add("MS_Teams_EEA");

            // ── OneDrive ──────────────────────────────────────────────────────────
            if (profile.UsesOneDrive)
            {
                // Determine tier from storage usage if available
                // OneDriveStorageGb is available from user_onedrive_usage
                required.Add("Onedrive_Plan1"); // Plan1 = 1 TB, sufficient for most users
            }

            // ── SharePoint ────────────────────────────────────────────────────────
            if (profile.UsesSharePoint)
                required.Add("Sharepoint_Plan1");

            // ── Office Apps ───────────────────────────────────────────────────────
            // Office platform detected from user_m365_app_detail:
            //   Desktop / Mac → needs full desktop install
            //   Web           → web apps only (no Apps_for_Enterprise needed)
            //   Mobile        → mobile apps only
            var platform = (profile.OfficePlatform ?? "").ToLowerInvariant();

            if (platform.StartsWith("desktop") || platform.StartsWith("mac"))
                required.Add("Apps_for_Enterprise");
            //else if (platform.StartsWith("web"))
            //    required.Add("NonPurch_Apps_Web");
            //else if (platform.StartsWith("mobile"))
            //    required.Add("NonPurch_Apps_Mobile");

            // ── Security / Identity ───────────────────────────────────────────────
            // These are not detectable from activity data — driven by
            // existing licence assignment (current coverage enforcement)
            // or explicit OrganizationComponents override.

            // ── Visio ─────────────────────────────────────────────────────────────
            // HasVisio is populated from user_m365_app_detail.product_type
            if (profile.HasVisio)
                required.Add("Vis_Plan1"); // minimum Visio plan

            // ── Project ───────────────────────────────────────────────────────────
            if (profile.HasProject)
                required.Add("Plan_Proj_Plan3"); // minimum Project plan

            return required;
        }

        private static string Norm(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            return s.Trim().ToLowerInvariant()
                    .Replace("/", "").Replace("\\", "")
                    .Replace("  ", " ");
        }
    }
    */


    // ══════════════════════════════════════════════════════════════════════════════
    // REQUIRED COMPONENT BUILDER
    //
    // Translates a user's activity profile (UserActivityProfile) into the set of
    // component SkuIds the solver must cover.
    //
    // Ported from LicenseOptimizer.Core.Analytics.RequiredComponentBuilder with
    // SeatUsage replaced by UserActivityProfile + ResolvedOptimizationSettings.
    //
    // Component ID mapping (catalog.yaml SkuId → same SkuId in license_component_map):
    //   ExOnline_Kiosk         → Exchange Kiosk
    //   ExOnline_Plan1         → Exchange Plan 1
    //   ExOnline_Plan2         → Exchange Plan 2
    //   ExOnline_Arch          → Exchange Archiving
    //   MS_Teams_EEA           → Microsoft Teams EEA
    //   NonPurch_OneDriveKiosk → OneDrive Kiosk (non-purchasable)
    //   Onedrive_Plan1         → OneDrive Plan 1
    //   Onedrive_Plan2         → OneDrive Plan 2
    //   NonPurch_SharepointKiosk → SharePoint Kiosk (non-purchasable)
    //   Sharepoint_Plan1       → SharePoint Plan 1
    //   Sharepoint_Plan2       → SharePoint Plan 2
    //   NonPurch_Apps_Web      → Office Web apps (non-purchasable)
    //   NonPurch_Apps_Mobile   → Office Mobile apps (non-purchasable)
    //   Apps_for_Enterprise    → Full desktop Office
    //   NonPurch_WinEnt        → Windows Enterprise entitlement
    //   Entra_ID_Plan1         → Entra ID Plan 1
    //   Entra_ID_Plan2         → Entra ID Plan 2
    //   Intune_Plan1           → Intune Plan 1
    //   Def_EP_Plan1           → Defender for Endpoint Plan 1
    //   Vis_Plan1              → Visio Plan 1
    //   Vis_Plan2              → Visio Plan 2
    //   Plan_Proj_Plan3        → Project Plan 3
    //   Plan_Proj_Plan5        → Project Plan 5
    //
    // New additions vs LicenseOptimizer.Core (from LPCS requirements doc):
    //   Def_EP_Plan2           → Defender for Endpoint Plan 2
    //   Def_O365_Plan1         → Defender for Office 365 Plan 1
    //   Def_O365_Plan2         → Defender for Office 365 Plan 2
    //   Entra_Suite            → Microsoft Entra Suite
    // ══════════════════════════════════════════════════════════════════════════════

    public static class RequiredComponentBuilder
    {
        /// <summary>
        /// Build the set of required component SkuIds from a user's activity profile
        /// and the resolved tenant/user optimization settings.
        /// </summary>
        public static HashSet<string> Build(
            UserActivityProfile profile,
            ResolvedOptimizationSettings settings)
        {
            var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // ── Exchange ──────────────────────────────────────────────────────────
            // RequiredExchangePlan is pre-computed by ActivityClassifier from
            // mailbox size using the resolved Exchange thresholds.
            var ex = Norm(profile.RequiredExchangePlan);
            if (ex is "kiosk") required.Add("ExOnline_Kiosk");
            else if (ex is "plan1" or "plan 1") required.Add("ExOnline_Plan1");
            else if (ex is "plan2" or "plan 2") required.Add("ExOnline_Plan2");
            else if (profile.UsesExchange) required.Add("ExOnline_Plan1"); // fallback: has Exchange but no plan determined

            // Archive: only include if user currently has it (TierClampRules will
            // verify and drop it if current coverage doesn't include it)
            if (profile.HasArchive && ex != "plan2" && ex != "plan 2")
                required.Add("ExOnline_Arch");

            // ── Microsoft Teams ───────────────────────────────────────────────────
            if (profile.UsesTeams)
                required.Add("MS_Teams_EEA");

            // ── OneDrive ──────────────────────────────────────────────────────────
            // RequiredOneDrivePlan pre-computed from storage size vs resolved thresholds.
            var od = Norm(settings.DetermineOneDrivePlan(profile.OneDriveStorageGb));
            if (od == "kiosk") required.Add("NonPurch_OneDriveKiosk");
            if (od == "plan1") required.Add("Onedrive_Plan1");
            if (od == "plan2") required.Add("Onedrive_Plan2");

            // ── SharePoint ────────────────────────────────────────────────────────
            // SharePoint tier mirrors OneDrive tier (they ship together in all plans)
            if (!string.IsNullOrWhiteSpace(settings.SharePointUsage) && settings.SharePointUsage.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                if (od == "kiosk") required.Add("NonPurch_SharepointKiosk");
                if (od == "plan1") required.Add("Sharepoint_Plan1");
                if (od == "plan2") required.Add("Sharepoint_Plan2");
            }

            // ── Office Apps ───────────────────────────────────────────────────────
            // OfficePlatform set by ActivityClassifier from M365AppDetail data.
            var officePlatform = Norm(profile.OfficePlatform?.Replace(" Inactive", ""));
            if (officePlatform == "desktop" || officePlatform == "mac")
                required.Add("Apps_for_Enterprise");   // full desktop suite
            else if (officePlatform == "web")
                required.Add("NonPurch_Apps_Web");
            else if (officePlatform == "mobile")
                required.Add("NonPurch_Apps_Mobile");

            // LocalOfficeUsage override from settings (reseller can force desktop Office)
            if (settings.LocalOfficeUsage)
                required.Add("Apps_for_Enterprise");

            // ── Windows Enterprise ────────────────────────────────────────────────
            if (string.IsNullOrWhiteSpace(settings.WindowsEnterprise))
                required.Add("NonPurch_WinEnt");

            // ── Entra ID ──────────────────────────────────────────────────────────
            var entraLevel = Norm(settings.EntraId);
            if (entraLevel == "plan2") required.Add("Entra_ID_Plan2");
            else if (entraLevel == "plan1") required.Add("Entra_ID_Plan1");

            // ── Intune ────────────────────────────────────────────────────────────
            var intuneLevel = Norm(settings.Intune);
            if (intuneLevel == "plan1" || intuneLevel == "plan2")
                required.Add("Intune_Plan1");

            // ── Defender for Endpoint ─────────────────────────────────────────────
            var defEP = Norm(settings.DefenderEndpoint);
            if (defEP == "plan2") required.Add("Def_EP_Plan2");
            else if (defEP == "plan1") required.Add("Def_EP_Plan1");

            // ── Defender for Office 365 ───────────────────────────────────────────
            var defO365 = Norm(settings.DefenderOffice365);
            if (defO365 == "plan2") required.Add("Def_O365_Plan2");
            else if (defO365 == "plan1") required.Add("Def_O365_Plan1");

            // ── Information Protection & Governance ───────────────────────────────
            // Covered by EMS_E3 → Entra_ID_Plan1 in the catalog tree.
            // Requiring Entra_ID_Plan1 is the correct signal to trigger EMS bundle.
            //if (settings.InformationProtection && !required.Contains("Entra_ID_Plan1"))
            //    required.Add("Entra_ID_Plan1");

            // ── Insider Risk Management / eDiscovery ──────────────────────────────
            // Both require E5 compliance tier. Requiring Def_O365_Plan2 pulls
            // the compliance-capable suites into consideration.
            if (settings.InsiderRiskManagement || settings.EDiscoveryAudit)
                if (!required.Contains("Def_O365_Plan2"))
                    required.Add("Def_O365_Plan2");

            // ── Visio ─────────────────────────────────────────────────────────────
            if (profile.HasVisio)
                required.Add("Vis_Plan1");    // minimum; TierClampRules will upgrade to Plan2 if current coverage warrants it

            // ── Project ───────────────────────────────────────────────────────────
            if (profile.HasProject)
                required.Add("Plan_Proj_Plan3");   // minimum

            return required;
        }

        private static string Norm(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return s.Trim()
                    .ToLowerInvariant()
                    .Replace(" ", string.Empty)
                    .Replace("/", string.Empty);
        }
    }
}
