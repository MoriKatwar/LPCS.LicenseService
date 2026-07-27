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

        // ── Activity Status (Step 1) ──────────────────────────────────────────────
        // Overall engagement level derived from overall_last_activity_date
        [Required]
        [MaxLength(20)]
        [Column("activity_status")]
        public string ActivityStatus { get; set; } = "Inactive"; // Active | Idle | Inactive

        [Column("days_since_last_activity")]
        public int? DaysSinceLastActivity { get; set; }

        [Column("overall_last_activity_date")]
        public DateOnly? OverallLastActivityDate { get; set; }

        // ── Segment ───────────────────────────────────────────────────────────────
        // Commercial | Charity — derived from tenant.tenant_type at classification time.
        // Charity tenants are eligible for nonprofit pricing (erp_charity column).
        [MaxLength(20)]
        [Column("segment")]
        public string Segment { get; set; } = "Commercial";

        // ── Detailed user type ────────────────────────────────────────────────────
        // Fine-grained classification based on Office365 app platform usage:
        //   F        — Mobile-only or Frontline licence (F1/F3)
        //   E3       — Uses Desktop (Windows or Mac) Office apps
        //   E1/F1    — Web-only Office usage (no desktop installs)
        //   E (Other)— Licensed but no clear Office platform signal
        //   E        — Licensed, AllowFrontlineDowngrade=false (NoFUsers equivalent)
        //   null     — Unlicensed / no M365AppDetail synced yet
        [MaxLength(20)]
        [Column("detailed_user_type")]
        public string? DetailedUserType { get; set; }

        // ── Office platform ───────────────────────────────────────────────────────
        // Primary Office app platform: Desktop | Mac | Web | Mobile | None
        // Appended with " Inactive" when last Office activity > IdleThresholdDays.
        // e.g. "Desktop", "Desktop Inactive", "Web", "None"
        [MaxLength(30)]
        [Column("office_platform")]
        public string? OfficePlatform { get; set; }

        // ── Teams platform ────────────────────────────────────────────────────────
        // Primary Teams app platform: Desktop | Web | Mobile | None
        // Appended with " Inactive" when last Teams activity > IdleThresholdDays.
        [MaxLength(30)]
        [Column("teams_platform")]
        public string? TeamsPlatform { get; set; }

        // ── Per-product active flags (Step 2 input) ───────────────────────────────
        // true = the user has used this product in the report period
        [Column("uses_exchange")] public bool UsesExchange { get; set; }
        [Column("uses_teams")] public bool UsesTeams { get; set; }
        [Column("uses_onedrive")] public bool UsesOneDrive { get; set; }
        [Column("uses_sharepoint")] public bool UsesSharePoint { get; set; }

        // Desktop Office app usage (requires Apps for Enterprise or Microsoft 365 Apps)
        [Column("uses_word")] public bool UsesWord { get; set; }
        [Column("uses_excel")] public bool UsesExcel { get; set; }
        [Column("uses_powerpoint")] public bool UsesPowerPoint { get; set; }
        [Column("uses_onenote")] public bool UsesOneNote { get; set; }
        [Column("uses_local_office")] public bool UsesLocalOffice { get; set; } // any desktop app

        // ── Exchange plan requirement (from mailbox size) ─────────────────────────
        [MaxLength(50)]
        [Column("required_exchange_plan")]
        public string? RequiredExchangePlan { get; set; } // Kiosk | Plan1 | Plan2 | None

        [Column("mailbox_size_gb")]
        public decimal? MailboxSizeGb { get; set; }

        // ── OneDrive storage ──────────────────────────────────────────────────────
        [Column("onedrive_storage_gb")]
        public decimal? OneDriveStorageGb { get; set; }

        // ── Teams engagement depth ────────────────────────────────────────────────
        [Column("teams_messages_total")] public long? TeamsMessagesTotal { get; set; }
        [Column("teams_calls_total")] public long? TeamsCallsTotal { get; set; }
        [Column("teams_meetings_total")] public long? TeamsMeetingsTotal { get; set; }
        // ── Visio / Project / Archive ─────────────────────────────────────────────
        [Column("has_visio")] public bool HasVisio { get; set; }
        [Column("has_project")] public bool HasProject { get; set; }
        [Column("has_archive")] public bool HasArchive { get; set; }


        [Required][Column("computed_at")] public DateTimeOffset ComputedAt { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
        // Navigation
        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
        public UserFeatureRequirement? FeatureRequirement { get; set; }
        public UserLicenseRecommendation? LicenseRecommendation { get; set; }
    }

}
