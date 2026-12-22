using LPCS.LicenseService.Domain;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Services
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
    //   Active   — last sign-in within ActiveThresholdDays   (default 30)
    //   Idle     — last sign-in within IdleThresholdDays     (default 90)
    //   LongIdle — last sign-in within LongIdleThresholdDays (default 180)
    //   Inactive — beyond LongIdleThresholdDays, or never signed in
    //
    // Additional computed values:
    //   DaysSinceLastActivity  — integer days from best activity date to today
    //   Per-product flags      — UsesExchange, UsesTeams, UsesOneDrive, etc.
    //   MailboxSizeGb          — for Step 2 Exchange plan determination
    //   RequiredExchangePlan   — Kiosk | Plan1 | Plan2 (from mailbox size thresholds)
    //
    // Thresholds come from ResolvedOptimizationSettings (Tenant→Reseller→Platform).
    // ══════════════════════════════════════════════════════════════════════════════

    public class ActivityClassifier : IActivityClassifier
    {
        private readonly LicenseDbContext _context;
        private readonly IOptimizationSettingsService _settings;
        private readonly ILogger<ActivityClassifier> _logger;

        public ActivityClassifier(
            LicenseDbContext context,
            IOptimizationSettingsService settings,
            ILogger<ActivityClassifier> logger)
        {
            _context = context;
            _settings = settings;
            _logger = logger;
        }

        public async Task<int> ClassifyTenantAsync(
            Guid tenantId, Guid resellerId, string tenantType = "standard")
        {
            // Segment derived from tenantType — passed in from OptimizationOrchestrator
            // which resolves tenant_type from AuthService before calling this step.
            var segment = string.Equals(tenantType, "charity", StringComparison.OrdinalIgnoreCase)
                ? "Charity"
                : "Commercial";
            _logger.LogInformation("Step 1 — ActivityClassifier starting for tenant {TenantId}", tenantId);

            var resolved = await _settings.ResolveAsync(tenantId, resellerId);
            var now = DateTimeOffset.UtcNow;
            var today = DateOnly.FromDateTime(DateTime.UtcNow);

            // ── Bulk load all data needed for this tenant ──────────────────────────
            var users = await _context.TenantUsers
                .Include(u => u.LicenseAssignments)
                .Where(u => u.TenantId == tenantId)
                .ToListAsync();

            // ── Segment: resolve from tenant_type via lpcs_auth ───────────────────
            // tenant_type "charity" → Charity, all others → Commercial.
            // We store it on the activity profile so downstream steps and the
            // optimization engine can use nonprofit pricing (erp_charity) when applicable.
            //
            // NOTE: tenant_type lives in lpcs_auth.tenants, not lpcs_data.
            // The TenantUser.TenantId references it but we don't have a cross-DB FK.
            // Segment is passed in as a parameter from the orchestrator which
            // resolves tenant_type from AuthService before calling ClassifyTenantAsync.
            // Default: Commercial (safe fallback when no cross-DB resolution available).
            // Override by passing tenantType = "charity" from the caller.

            var appActivity = await _context.UserAppActivities
                .Where(a => a.TenantId == tenantId)
                .ToDictionaryAsync(a => a.TenantUserId);

            var mailbox = await _context.UserMailboxUsages
                .Where(m => m.TenantId == tenantId)
                .ToDictionaryAsync(m => m.TenantUserId);

            var teams = await _context.UserTeamsActivities
                .Where(t => t.TenantId == tenantId)
                .ToDictionaryAsync(t => t.TenantUserId);

            var onedrive = await _context.UserOneDriveUsages
                .Where(o => o.TenantId == tenantId)
                .ToDictionaryAsync(o => o.TenantUserId);

            var m365Apps = await _context.UserM365AppDetails
                .Where(m => m.TenantId == tenantId)
                .ToDictionaryAsync(m => m.TenantUserId);

            // ── Load or prepare profile rows ───────────────────────────────────────
            var existing = await _context.UserActivityProfiles
                .Where(p => p.TenantId == tenantId)
                .ToDictionaryAsync(p => p.TenantUserId);

            var inserts = new List<UserActivityProfile>();
            var count = 0;

            foreach (var user in users)
            {
                appActivity.TryGetValue(user.Id, out var app);
                mailbox.TryGetValue(user.Id, out var mb);
                teams.TryGetValue(user.Id, out var tm);
                onedrive.TryGetValue(user.Id, out var od);
                m365Apps.TryGetValue(user.Id, out var apps);

                // ── PRIMARY: last successful sign-in from signInActivity ─────────────
                // This is the definitive "is the user active" signal.
                // Stored in TenantUser.LastSignInDateTime from Graph signInActivity.
                var signInDate = user.LastSignInDateTime.HasValue
                    ? DateOnly.FromDateTime(user.LastSignInDateTime.Value.UtcDateTime)
                    : (DateOnly?)null;

                // ── SECONDARY: product-specific activity dates ────────────────────
                // Only used as fallback when signInActivity is not available.
                var productDates = new[]
                {
                app?.OverallLastActivityDate,
                mb?.LastActivityDate,
                tm?.LastActivityDate,
                od?.LastActivityDate,
            }.Where(d => d.HasValue).Select(d => d!.Value).ToArray();

                var productDate = productDates.Length > 0 ? productDates.Max() : (DateOnly?)null;

                // ── Best activity date: sign-in first, product dates as fallback ───
                // Take the most recent across both signals so we never under-count.
                var overallDate = (signInDate, productDate) switch
                {
                    (not null, not null) => signInDate.Value.DayNumber >= productDate.Value.DayNumber
                                            ? signInDate : productDate,
                    (not null, null) => signInDate,
                    (null, not null) => productDate,
                    _ => (DateOnly?)null
                };

                var daysSince = overallDate.HasValue
                    ? Math.Max(0, today.DayNumber - overallDate.Value.DayNumber)
                    : (int?)null;

                // ── Activity status ───────────────────────────────────────────────
                // Priority (mirrors reference ComputeStatus):
                //   Blocked  — account_enabled = false
                //   New      — created within 30 days (no activity data yet)
                //   Active   — last sign-in within ActiveThresholdDays   (default 30)
                //   Idle     — last sign-in within IdleThresholdDays     (default 90)
                //   LongIdle — last sign-in within LongIdleThresholdDays (default 180)
                //   Inactive — beyond LongIdleThresholdDays or never signed in
                var isBlocked = !user.AccountEnabled;
                var isNew = (today.DayNumber - DateOnly.FromDateTime(
                                    user.SyncedAt.UtcDateTime).DayNumber) < 30
                             && !overallDate.HasValue;

                var status = isBlocked ? "Blocked"
                    : isNew ? "New"
                    : resolved.DetermineActivityStatus(daysSince);

                // ══════════════════════════════════════════════════════════════════
                // PER-PRODUCT USAGE FLAGS
                // Source: user_m365_app_detail (Windows, Mac, Web, Mobile columns)
                //         user_app_activity    (last activity dates per product)
                // ══════════════════════════════════════════════════════════════════

                // ── Exchange / Email ──────────────────────────────────────────────
                var usesExchange = app?.ExchangeLastActivityDate.HasValue == true;

                // ── OneDrive ──────────────────────────────────────────────────────
                var usesOneDrive = app?.OneDriveLastActivityDate.HasValue == true
                                  || (od?.StorageUsedGb ?? 0) > 0;

                // ── SharePoint ────────────────────────────────────────────────────
                var usesSharePoint = app?.SharePointLastActivityDate.HasValue == true;

                // ── Office apps — per platform (mirrors reference ComputeStatus) ──
                //
                // Desktop = Windows
                var desktopUsed =
                    apps?.OutlookWindows == true ||
                    apps?.WordWindows == true ||
                    apps?.ExcelWindows == true ||
                    apps?.PowerPointWindows == true ||
                    apps?.OneNoteWindows == true;

                // Mac — real Mac columns now available (synced from getM365AppUserDetail)
                var macUsed =
                    apps?.OutlookMac == true ||
                    apps?.WordMac == true ||
                    apps?.ExcelMac == true ||
                    apps?.PowerPointMac == true ||
                    apps?.OneNoteMac == true;

                // Web
                var webUsed =
                    apps?.OutlookWeb == true ||
                    apps?.WordWeb == true ||
                    apps?.ExcelWeb == true ||
                    apps?.PowerPointWeb == true ||
                    apps?.OneNoteWeb == true;

                // Mobile
                var mobileUsed =
                    apps?.OutlookMobile == true ||
                    apps?.WordMobile == true ||
                    apps?.ExcelMobile == true ||
                    apps?.PowerPointMobile == true ||
                    apps?.TeamsMobile == true;

                // ── Office platform priority (Desktop > Mac > Web > Mobile > None) ─
                var officePlatform =
                    desktopUsed ? "Desktop" :
                    macUsed ? "Mac" :
                    webUsed ? "Web" :
                    mobileUsed ? "Mobile" :
                                  "None";

                // ── Office inactive flag ──────────────────────────────────────────
                // Reference logic: if OfficeRefreshDate - OfficeLastActive > LongIdleDays
                // In LPCS: use overallDate (last sign-in) vs app last activity date.
                // Mark as "Inactive" suffix when user signed in but hasn't used Office
                // in more than IdleThresholdDays.
                var appLastActivity = apps?.LastActivityDate;
                var officeIsInactive =
                    appLastActivity.HasValue &&
                    overallDate.HasValue &&
                    (today.DayNumber - appLastActivity.Value.DayNumber)
                        > resolved.IdleThresholdDays;

                if (officeIsInactive && officePlatform != "None")
                    officePlatform = officePlatform + " Inactive";  // e.g. "Desktop Inactive"

                // ── Teams platform ────────────────────────────────────────────────
                // Priority: Desktop (Windows) > Mac > Web > Mobile > None
                var teamsDesktop = apps?.TeamsWindows == true;
                var teamsMacFlag = apps?.TeamsMac == true;
                var teamsWeb = apps?.TeamsWeb == true;
                var teamsMobile = apps?.TeamsMobile == true;

                var teamsPlatform =
                    teamsDesktop ? "Desktop" :
                    teamsMacFlag ? "Mac" :
                    teamsWeb ? "Web" :
                    teamsMobile ? "Mobile" :
                                   "None";

                // Same inactive logic for Teams
                var teamsLastActivity = app?.TeamsLastActivityDate;
                var teamsIsInactive =
                    teamsLastActivity.HasValue &&
                    overallDate.HasValue &&
                    (today.DayNumber - teamsLastActivity.Value.DayNumber)
                        > resolved.IdleThresholdDays;

                if (teamsIsInactive && teamsPlatform != "None")
                    teamsPlatform = teamsPlatform + " Inactive";

                // ── UsesTeams — any active Teams usage ────────────────────────────
                var usesTeams =
                    app?.TeamsLastActivityDate.HasValue == true ||
                    (tm?.TeamChatMessageCount ?? 0) > 0 ||
                    (tm?.CallCount ?? 0) > 0;

                // ── Per-app flags ─────────────────────────────────────────────────
                var usesLocalOffice = apps?.UsesLocalOffice == true || desktopUsed || macUsed;
                var usesWord = apps?.WordWindows == true || apps?.WordWeb == true || apps?.WordMobile == true;
                var usesExcel = apps?.ExcelWindows == true || apps?.ExcelWeb == true || apps?.ExcelMobile == true;
                var usesPowerPoint = apps?.PowerPointWindows == true || apps?.PowerPointWeb == true || apps?.PowerPointMobile == true;
                var usesOneNote = apps?.OneNoteWindows == true || apps?.OneNoteWeb == true;

                // ── DetailedUserType ──────────────────────────────────────────────
                // Primary signal: Office app platform (Desktop/Mac/Web/Mobile)
                // Secondary: current licence name when platform signal is absent
                //
                // Values:
                //   F        — Mobile-only Office usage OR F1/F3 licence
                //   E3       — Desktop (Windows or Mac) Office usage
                //   E1/F1    — Web-only Office usage
                //   E3/E5    — Licence name contains E3/E5 but no app usage data
                //   E1       — Licence name contains E1 but no app usage data
                //   F        — Licence name contains F1/F3 and AllowFrontlineDowngrade
                //   E (Other)— Licenced but no platform signal AND no recognisable licence tier
                //   null     — No licence and no M365AppDetail synced yet
                //
                // AllowFrontlineDowngrade = false (NoFUsers equivalent) forces "E"
                var basePlatform = officePlatform.Replace(" Inactive", "");

                // Step 1: derive from app platform (most reliable)
                string? detailedUserType = basePlatform == "Mobile" ? "F"
                    : basePlatform is "Desktop" or "Mac" ? "E3"
                    : basePlatform == "Web" ? "E1/F1"
                    : null;   // no platform signal — fall through to licence-based

                // Step 2: if no app platform signal, derive from current licence name
                if (detailedUserType is null)
                {
                    // Get the highest-value licence assigned to this user
                    var assignments = user.LicenseAssignments
                        .Where(a => (a.AssignmentStatus == "Active" || a.AssignmentStatus == "Warning"))
                        .ToList();

                    // Build licence string from BOTH ProductName and SkuPartNumber
                    // ProductName may contain component names ("O365 BUSINESS ESSENTIALS")
                    // SkuPartNumber humanized catches "Business_Basic" → "business basic"
                    var licLower = string.Join(" ",
                        assignments.SelectMany(a => new[]
                        {
                        (a.ProductName  ?? "").ToLowerInvariant(),
                        (a.SkuPartNumber ?? "").Replace('_', ' ').Replace('-', ' ').ToLowerInvariant()
                        }));

                    if (!string.IsNullOrWhiteSpace(licLower))
                    {
                        detailedUserType =
                            // NoFUsers equivalent — always E when frontline not allowed
                            !resolved.AllowFrontlineDowngrade ? "E"
                            // F-type licence — match both full product name and humanized sku_part_number
                            // e.g. "Microsoft 365 F1", "microsoft_365_f1" → "m365 f1"
                            : licLower.Contains("microsoft 365 f1")
                              || licLower.Contains("microsoft 365 f3")
                              || licLower.Contains("office 365 f3")
                              || licLower.Contains("m365 f1")
                              || licLower.Contains("m365 f3")
                              || licLower.Contains("o365 f3") ? "F"
                            // E5 — Microsoft 365 E5 / Office 365 E5
                            : licLower.Contains("microsoft 365 e5")
                              || licLower.Contains("office 365 e5")
                              || licLower.Contains("m365 e5") ? "E3"
                            // E3 — Microsoft 365 E3 / Office 365 E3 (not EMS E3 component)
                            : licLower.Contains("microsoft 365 e3")
                              || licLower.Contains("office 365 e3")
                              || licLower.Contains("m365 e3")
                              || licLower.Contains("enterprisepack") ? "E3"
                            // E1 — Microsoft 365 E1 / Office 365 E1
                            : licLower.Contains("microsoft 365 e1")
                              || licLower.Contains("office 365 e1")
                              || licLower.Contains("standardpack") ? "E1/F1"
                            // Business Premium / Standard (desktop Office included)
                            : licLower.Contains("business premium")
                              || licLower.Contains("business standard") ? "E3"
                            // Business Basic / O365 Business Essentials (old name) = no desktop Office
                            : licLower.Contains("business basic")
                              || licLower.Contains("business essentials")
                              || licLower.Contains("o365 business") ? "E1/F1"
                            // Has some licence but unrecognised tier
                            : "E (Other)";
                    }
                    else
                    {
                        // No licence assignment at all
                        detailedUserType = null;
                    }
                }

                // ── Mailbox / Exchange plan ───────────────────────────────────────
                // FIX: Only classify User-type mailboxes (mirrors ComputeExchangeOnline).
                // Shared mailboxes, room and equipment mailboxes are RecipientType != "User"
                // and must NOT get a Kiosk/Plan1/Plan2 plan — they inflate F-tier counts.

                var mailboxGb = mb?.MailboxSizeGb;
                var recipientType = (mb?.RecipientType ?? "").Trim();
                var isUserMailbox = string.IsNullOrEmpty(recipientType) ||
                    recipientType.Equals("User", StringComparison.OrdinalIgnoreCase);
                var exchangePlan = isUserMailbox
                    ? resolved.DetermineExchangePlan(mailboxGb)
                    : null;   // shared/room/equipment mailbox — no Exchange plan assigned

                // ── OneDrive storage ──────────────────────────────────────────────
                var oneDriveGb = od?.StorageUsedGb;

                // ── Teams engagement ──────────────────────────────────────────────
                var teamsMessages = tm?.TeamChatMessageCount + tm?.PrivateChatMessageCount;
                var teamsCalls = tm?.CallCount;
                var teamsMeetings = tm?.MeetingCount;

                if (existing.TryGetValue(user.Id, out var profile))
                {
                    profile.UserPrincipalName = user.UserPrincipalName;
                    profile.ActivityStatus = status;
                    profile.DaysSinceLastActivity = daysSince;
                    profile.OverallLastActivityDate = overallDate;
                    profile.UsesExchange = usesExchange;
                    profile.UsesTeams = usesTeams;
                    profile.UsesOneDrive = usesOneDrive;
                    profile.UsesSharePoint = usesSharePoint;
                    profile.UsesWord = usesWord;
                    profile.UsesExcel = usesExcel;
                    profile.UsesPowerPoint = usesPowerPoint;
                    profile.UsesOneNote = usesOneNote;
                    profile.UsesLocalOffice = usesLocalOffice;
                    profile.Segment = segment;
                    profile.DetailedUserType = detailedUserType;
                    profile.OfficePlatform = officePlatform;   // Desktop|Mac|Web|Mobile|None [+Inactive]
                    profile.TeamsPlatform = teamsPlatform;    // Desktop|Web|Mobile|None [+Inactive]
                    profile.RequiredExchangePlan = exchangePlan;
                    profile.MailboxSizeGb = mailboxGb;
                    profile.OneDriveStorageGb = oneDriveGb;
                    profile.TeamsMessagesTotal = teamsMessages;
                    profile.TeamsCallsTotal = teamsCalls;
                    profile.TeamsMeetingsTotal = teamsMeetings;
                    profile.HasVisio = apps?.HasVisio ?? false;
                    profile.HasProject = apps?.HasProject ?? false;
                    profile.HasArchive = mb?.HasArchive ?? false;
                    profile.ComputedAt = now;
                    profile.UpdatedAt = now;
                }
                else
                {
                    inserts.Add(new UserActivityProfile
                    {
                        Id = Guid.NewGuid(),
                        TenantId = tenantId,
                        TenantUserId = user.Id,
                        UserPrincipalName = user.UserPrincipalName,
                        ActivityStatus = status,
                        DaysSinceLastActivity = daysSince,
                        OverallLastActivityDate = overallDate,
                        UsesExchange = usesExchange,
                        UsesTeams = usesTeams,
                        UsesOneDrive = usesOneDrive,
                        UsesSharePoint = usesSharePoint,
                        UsesWord = usesWord,
                        UsesExcel = usesExcel,
                        UsesPowerPoint = usesPowerPoint,
                        UsesOneNote = usesOneNote,
                        UsesLocalOffice = usesLocalOffice,
                        Segment = segment,
                        DetailedUserType = detailedUserType,
                        OfficePlatform = officePlatform,
                        TeamsPlatform = teamsPlatform,
                        RequiredExchangePlan = exchangePlan,
                        MailboxSizeGb = mailboxGb,
                        OneDriveStorageGb = oneDriveGb,
                        TeamsMessagesTotal = teamsMessages,
                        TeamsCallsTotal = teamsCalls,
                        TeamsMeetingsTotal = teamsMeetings,
                        HasVisio = apps?.HasVisio ?? false,
                        HasProject = apps?.HasProject ?? false,
                        HasArchive = mb?.HasArchive ?? false,
                        ComputedAt = now,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
                count++;
            }

            if (inserts.Count > 0)
                _context.UserActivityProfiles.AddRange(inserts);

            await _context.SaveChangesAsync();

            _logger.LogInformation(
                "Step 1 complete — {Total} profiles for tenant {TenantId} " +
                "(Active: {Active}, Idle: {Idle}, Inactive: {Inactive})",
                count, tenantId,
                existing.Values.Concat(inserts).Count(p => p.ActivityStatus == "Active"),
                existing.Values.Concat(inserts).Count(p => p.ActivityStatus == "Idle"),
                existing.Values.Concat(inserts).Count(p => p.ActivityStatus == "Inactive"));

            return count;
        }
    }
}
