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
            if (ex is "kiosk") required.Add("EXCHANGEDESKLESS");
            else if (ex is "plan1" or "plan 1") required.Add("EXCHANGESTANDARD");
            else if (ex is "plan2" or "plan 2") required.Add("EXCHANGEENTERPRISE");
            else if (profile.UsesExchange) required.Add("EXCHANGESTANDARD"); // fallback: has Exchange but no plan determined

            // Archive: require ExOnline_Arch only if user currently has it
            // (TierClampRules will handle enforcement — we signal the intent here)
            if (profile.HasArchive && ex != "plan2" && ex != "plan 2")
                required.Add("EXCHANGEARCHIVE_ADDON");

            // ── Teams ─────────────────────────────────────────────────────────────
            // Teams is Optional on all plans (not bundled).
            // MS_Teams_EEA = standard Teams add-on for EEA region.
            if (profile.UsesTeams)
                required.Add("Microsoft_Teams_EEA_New");

            // ── OneDrive ──────────────────────────────────────────────────────────
            if (profile.UsesOneDrive)
            {
                // Determine tier from storage usage if available
                // OneDriveStorageGb is available from user_onedrive_usage
                required.Add("WACONEDRIVESTANDARD"); // Plan1 = 1 TB, sufficient for most users
            }

            // ── SharePoint ────────────────────────────────────────────────────────
            if (profile.UsesSharePoint)
                required.Add("SHAREPOINTSTANDARD");

            // ── Office Apps ───────────────────────────────────────────────────────
            // Office platform detected from user_m365_app_detail:
            //   Desktop / Mac → needs full desktop install
            //   Web           → web apps only (no Apps_for_Enterprise needed)
            //   Mobile        → mobile apps only
            var platform = (profile.OfficePlatform ?? "").ToLowerInvariant();

            if (platform.StartsWith("desktop") || platform.StartsWith("mac"))
                required.Add("OFFICESUBSCRIPTION");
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
                required.Add("VISIOONLINE_PLAN1"); // minimum Visio plan

            // ── Project ───────────────────────────────────────────────────────────
            if (profile.HasProject)
                required.Add("PROJECTPROFESSIONAL"); // minimum Project plan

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
}
