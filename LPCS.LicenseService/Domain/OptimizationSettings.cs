using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // OPTIMIZATION SETTINGS — 5-level hierarchical inheritance
    //
    // Scope hierarchy (lowest wins = highest priority):
    //   system     → hardcoded platform defaults (never in DB, always in code)
    //   superadmin → global platform row(s) set by SuperAdmin
    //   reseller   → reseller_id set, applies to all tenants under that reseller
    //   tenant     → tenant_id set, applies to all users in that tenant
    //   user       → tenant_user_id set, applies to one specific user only
    //
    // Resolution order (highest priority first):
    //   user → tenant → reseller → superadmin → system defaults
    //
    // All settings fields are nullable.
    //   null   = "inherit from parent scope"
    //   non-null = override at this scope
    //
    // Permission model:
    //   superadmin scope  → writable by SuperAdmin only
    //   reseller scope    → writable by SuperAdmin + Reseller
    //   tenant scope      → writable by SuperAdmin + Reseller
    //   user scope        → writable by SuperAdmin + Reseller
    //   Read-only for end users at all scopes.
    // ══════════════════════════════════════════════════════════════════════════════

    [Table("optimization_settings")]
    [Index(nameof(Scope), Name = "idx_os_scope")]
    [Index(nameof(ResellerId), Name = "idx_os_reseller")]
    [Index(nameof(TenantId), Name = "idx_os_tenant")]
    [Index(nameof(TenantUserId), Name = "idx_os_user")]
    public class OptimizationSettings
    {
        [Key][Column("id")] public Guid Id { get; set; }

        /// <summary>
        /// Discriminator: "superadmin" | "reseller" | "tenant" | "user"
        /// "system" scope is never stored in DB — it is the hardcoded PlatformDefaults.
        /// </summary>
        [Required]
        [MaxLength(20)]
        [Column("scope")]
        public string Scope { get; set; } = "superadmin";

        // ── Scope foreign keys (only the relevant key is set per scope) ──────────

        /// <summary>Set when Scope = "reseller". FK → resellers.id</summary>
        [Column("reseller_id")]
        public Guid? ResellerId { get; set; }

        /// <summary>Set when Scope = "tenant". FK → tenants.id</summary>
        [Column("tenant_id")]
        public Guid? TenantId { get; set; }

        /// <summary>Set when Scope = "user". FK → tenant_users.id</summary>
        [Column("tenant_user_id")]
        public Guid? TenantUserId { get; set; }

        // ── Exchange thresholds ───────────────────────────────────────────────────
        [Column("exchange_kiosk_max_gb", TypeName = "numeric(8,2)")]
        public decimal? ExchangeKioskMaxGb { get; set; }

        [Column("exchange_plan1_max_gb", TypeName = "numeric(8,2)")]
        public decimal? ExchangePlan1MaxGb { get; set; }

        // ── OneDrive thresholds ───────────────────────────────────────────────────
        [Column("onedrive_kiosk_max_gb", TypeName = "numeric(10,2)")]
        public decimal? OneDriveKioskMaxGb { get; set; }

        [Column("onedrive_plan1_max_gb", TypeName = "numeric(10,2)")]
        public decimal? OneDrivePlan1MaxGb { get; set; }

        // ── Activity thresholds ───────────────────────────────────────────────────
        [Column("active_threshold_days")] public int? ActiveThresholdDays { get; set; }
        [Column("idle_threshold_days")] public int? IdleThresholdDays { get; set; }
        [Column("long_idle_threshold_days")] public int? LongIdleThresholdDays { get; set; }

        // ── Inactive user handling ────────────────────────────────────────────────
        [MaxLength(20)]
        [Column("inactive_user_action")]
        public string? InactiveUserAction { get; set; }

        [Column("allow_frontline_downgrade")] public bool? AllowFrontlineDowngrade { get; set; }
        [MaxLength(50)]
        [Column("minimum_tier_floor")]
        public string? MinimumTierFloor { get; set; }

        // ── Segment ───────────────────────────────────────────────────────────────
        [MaxLength(20)][Column("tenant_type")] public string? TenantType { get; set; }
        [Column("is_charity")] public bool? IsCharity { get; set; }
        [Column("is_education")] public bool? IsEducation { get; set; }

        // ── Security add-ons: Auto | Ignore | Plan1 | Plan2 ──────────────────────
        [MaxLength(10)][Column("defender_endpoint")] public string? DefenderEndpoint { get; set; }
        [MaxLength(10)][Column("defender_office365")] public string? DefenderOffice365 { get; set; }
        [MaxLength(10)][Column("entra_id")] public string? EntraId { get; set; }
        [MaxLength(10)][Column("intune")] public string? Intune { get; set; }

        // ── Environment: Auto | Ignore | Required ────────────────────────────────
        [MaxLength(10)][Column("windows_enterprise")] public string? WindowsEnterprise { get; set; }
        [MaxLength(10)][Column("sharepoint_usage")] public string? SharePointUsage { get; set; }

        // ── Compliance features ───────────────────────────────────────────────────
        [Column("information_protection")] public bool? InformationProtection { get; set; }
        [Column("insider_risk_management")] public bool? InsiderRiskManagement { get; set; }
        [Column("ediscovery_audit")] public bool? EDiscoveryAudit { get; set; }
        [Column("local_office_usage")] public bool? LocalOfficeUsage { get; set; }

        // ── Lifecycle ─────────────────────────────────────────────────────────────
        [Column("is_active")] public bool IsActive { get; set; } = true;
        [Column("created_by")] public Guid? CreatedBy { get; set; }
        [Column("updated_by")] public Guid? UpdatedBy { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    }

    public class ResolvedOptimizationSettings
    {
        // ── Thresholds ────────────────────────────────────────────────────────────
        public decimal ExchangeKioskMaxGb { get; set; } = 2m;
        public decimal ExchangePlan1MaxGb { get; set; } = 50m;
        public decimal OneDriveKioskMaxGb { get; set; } = 2m;
        public decimal OneDrivePlan1MaxGb { get; set; } = 1024m;

        // ── Activity ──────────────────────────────────────────────────────────────
        public int ActiveThresholdDays { get; set; } = 30;
        public int IdleThresholdDays { get; set; } = 90;
        public int LongIdleThresholdDays { get; set; } = 180;
        public string InactiveUserAction { get; set; } = "Downgrade";
        public bool AllowFrontlineDowngrade { get; set; } = true;
        public string? MinimumTierFloor { get; set; } = null;

        // ── Segments (GAP 3 FIX) ──────────────────────────────────────────────────
        public string? TenantType { get; set; } = null;
        public bool IsCharity { get; set; } = false;
        public bool IsEducation { get; set; } = false;
        // Commercial is always true — not stored

        /// <summary>Effective segment for price-list selection. Priority: Charity > Education > Commercial.</summary>
        public string EffectiveSegment =>
            IsCharity ? "Charity" :
            IsEducation ? "Education" :
            TenantType ?? "Commercial";

        // ── Detection: Defender/Entra/Intune (GAP 1 FIX: Auto|Ignore|Plan1|Plan2) ─
        public string DefenderEndpoint { get; set; } = "Auto";
        public string DefenderOffice365 { get; set; } = "Auto";
        public string EntraId { get; set; } = "Auto";
        public string Intune { get; set; } = "Auto";

        // ── Detection: Windows/SharePoint (GAP 2 FIX: Auto|Ignore|Required) ───────
        public string WindowsEnterprise { get; set; } = "Auto";
        public string SharePointUsage { get; set; } = "Auto";

        // ── Environment ───────────────────────────────────────────────────────────
        public bool InformationProtection { get; set; } = false;
        public bool InsiderRiskManagement { get; set; } = false;
        public bool EDiscoveryAudit { get; set; } = false;
        public bool LocalOfficeUsage { get; set; } = false;

        public string? UserTypeOverride { get; set; } = null;
        public string ResolvedFrom { get; set; } = "platform";

        // ── Helpers ───────────────────────────────────────────────────────────────
        public string? DetermineExchangePlan(decimal? gb) => gb switch
        {
            null => null,
            _ when gb < ExchangeKioskMaxGb => "Kiosk",
            _ when gb < ExchangePlan1MaxGb => "Plan1",
            _ => "Plan2"
        };

        public string? DetermineOneDrivePlan(decimal? gb) => gb switch
        {
            null => null,
            _ when gb < OneDriveKioskMaxGb => "Kiosk",
            _ when gb < OneDrivePlan1MaxGb => "Plan1",
            _ => "Plan2"
        };

        public string DetermineActivityStatus(int? days) => days switch
        {
            null => "Inactive",
            _ when days <= ActiveThresholdDays => "Active",
            _ when days <= IdleThresholdDays => "Idle",
            _ when days <= LongIdleThresholdDays => "LongIdle",
            _ => "Inactive"
        };
    }
}
