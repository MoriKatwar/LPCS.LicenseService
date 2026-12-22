using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 1 — USER ACTIVITY PROFILE
    // Written by ActivityClassifier. Summarises what each user actually does across
    // all Microsoft 365 products in the last 90 days.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("user_activity_profiles")]
    [Index(nameof(TenantId), Name = "idx_uap_tenant")]
    [Index(nameof(TenantUserId), Name = "idx_uap_user")]
    public class UserActivityProfile
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Required][Column("tenant_id")] public Guid TenantId { get; set; }
        [Required][Column("tenant_user_id")] public Guid TenantUserId { get; set; }

        [MaxLength(255)]
        [Column("user_principal_name")]
        public string? UserPrincipalName { get; set; }

        // ── Activity status ───────────────────────────────────────────────────────
        // Active | Idle | LongIdle | Inactive | Blocked | New
        [Required]
        [MaxLength(20)]
        [Column("activity_status")]
        public string ActivityStatus { get; set; } = "Inactive";

        [Column("days_since_last_activity")]
        public int? DaysSinceLastActivity { get; set; }

        [Column("overall_last_activity_date")]
        public DateOnly? OverallLastActivityDate { get; set; }

        // ── Per-product active flags ──────────────────────────────────────────────
        [Column("uses_exchange")] public bool UsesExchange { get; set; }
        [Column("uses_teams")] public bool UsesTeams { get; set; }
        [Column("uses_onedrive")] public bool UsesOneDrive { get; set; }
        [Column("uses_sharepoint")] public bool UsesSharePoint { get; set; }

        // Office app usage
        [Column("uses_word")] public bool UsesWord { get; set; }
        [Column("uses_excel")] public bool UsesExcel { get; set; }
        [Column("uses_powerpoint")] public bool UsesPowerPoint { get; set; }
        [Column("uses_onenote")] public bool UsesOneNote { get; set; }
        [Column("uses_local_office")] public bool UsesLocalOffice { get; set; }

        // ── Exchange plan requirement ─────────────────────────────────────────────
        [MaxLength(50)]
        [Column("required_exchange_plan")]
        public string? RequiredExchangePlan { get; set; }   // Kiosk | Plan1 | Plan2

        [Column("mailbox_size_gb")]
        public decimal? MailboxSizeGb { get; set; }

        // ── OneDrive storage ──────────────────────────────────────────────────────
        [Column("onedrive_storage_gb")]
        public decimal? OneDriveStorageGb { get; set; }

        // ── Teams engagement depth ────────────────────────────────────────────────
        [Column("teams_messages_total")] public long? TeamsMessagesTotal { get; set; }
        [Column("teams_calls_total")] public long? TeamsCallsTotal { get; set; }
        [Column("teams_meetings_total")] public long? TeamsMeetingsTotal { get; set; }

        // ══════════════════════════════════════════════════════════════════════════
        // FIELDS ADDED — required by ActivityClassifier, FeatureMapper,
        //                UserTypeClassifier and OptimizationEngine
        // ══════════════════════════════════════════════════════════════════════════

        // ── Detailed user type ────────────────────────────────────────────────────
        // Written by UserTypeClassifier (centralized, after every sync).
        // Values:  "E3" | "E1/F1" | "F" | "E (Other)" | null
        //
        // Priority applied by engine:
        //   1. TenantUser.OverrideUserType (reseller manual override)
        //   2. DetailedUserType            (this field — usage + licence based)
        [MaxLength(10)]
        [Column("detailed_user_type")]
        public string? DetailedUserType { get; set; }

        // ── Office app platform ───────────────────────────────────────────────────
        // Highest platform the user has actively used Office apps on.
        // Values: "Desktop" | "Mac" | "Web" | "Mobile" | "None"
        //         May have " Inactive" suffix: "Desktop Inactive"
        // Written by ActivityClassifier.
        [MaxLength(30)]
        [Column("office_platform")]
        public string? OfficePlatform { get; set; }

        // ── Teams platform ────────────────────────────────────────────────────────
        // Values: "Desktop" | "Mac" | "Web" | "Mobile" | "None"
        //         May have " Inactive" suffix
        [MaxLength(30)]
        [Column("teams_platform")]
        public string? TeamsPlatform { get; set; }

        // ── Segment ───────────────────────────────────────────────────────────────
        // "Commercial" | "Charity" — drives price selection in OptimizationEngine
        // Resolved from tenant_type via AuthService before ActivityClassifier runs.
        [MaxLength(20)]
        [Column("segment")]
        public string? Segment { get; set; }

        // ── Add-on product flags ──────────────────────────────────────────────────
        // Detected from user_m365_app_details.product_type column.
        // Used by FeatureMapper and RequiredComponentBuilder.
        [Column("has_visio")] public bool HasVisio { get; set; }
        [Column("has_project")] public bool HasProject { get; set; }

        // ── Device usage — populated by SyncDeviceUsageAsync via InventoryMerger ──
        // Source:
        //   UsesIntune           ← device.IsEnabled90d (Intune enrolled + synced < 90d)
        //   UsesDefender         ← TenantUserDeviceLink.LastSeenUtc < 90d (hunting/sign-in edge)
        //   UsesWindowsEnterprise← device.OsEdition == "Enterprise" (no recency gate — license attr)
        [Column("uses_intune")] public bool UsesIntune { get; set; }
        [Column("uses_defender")] public bool UsesDefender { get; set; }
        [Column("uses_windows_enterprise")] public bool UsesWindowsEnterprise { get; set; }

        // ── Exchange archive ──────────────────────────────────────────────────────
        // True when the user's mailbox has an archive enabled.
        // Used by RequiredComponentBuilder to add ExOnline_Arch to requirements.
        [Column("has_archive")] public bool HasArchive { get; set; }

        // ── Timestamps ───────────────────────────────────────────────────────────
        [Required][Column("computed_at")] public DateTimeOffset ComputedAt { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }

        // ── Navigation ────────────────────────────────────────────────────────────
        [ForeignKey(nameof(TenantUserId))]
        public TenantUser TenantUser { get; set; } = null!;

        public UserFeatureRequirement? FeatureRequirement { get; set; }
        public UserLicenseRecommendation? LicenseRecommendation { get; set; }
    }

}
