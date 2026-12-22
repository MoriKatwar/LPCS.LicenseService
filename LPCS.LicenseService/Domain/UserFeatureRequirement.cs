using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 2 — USER FEATURE REQUIREMENTS
    // Written by FeatureMapper. Translates activity profile into a set of M365
    // features the user genuinely needs. Each flag is a capability requirement,
    // not a product assignment.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("user_feature_requirements")]
    [Index(nameof(TenantId), Name = "idx_ufr_tenant")]
    [Index(nameof(TenantUserId), Name = "idx_ufr_user")]
    public class UserFeatureRequirement
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Required][Column("tenant_id")] public Guid TenantId { get; set; }
        [Required][Column("tenant_user_id")] public Guid TenantUserId { get; set; }

        // ── Email ─────────────────────────────────────────────────────────────────
        [Column("needs_email")] public bool NeedsEmail { get; set; } // Exchange of any tier
        [Column("needs_email_kiosk")] public bool NeedsEmailKiosk { get; set; } // Exchange Kiosk only (<2GB)
        [Column("needs_email_plan1")] public bool NeedsEmailPlan1 { get; set; } // Exchange Plan 1 (2-50GB)
        [Column("needs_email_plan2")] public bool NeedsEmailPlan2 { get; set; } // Exchange Plan 2 (>50GB)

        // ── Collaboration ─────────────────────────────────────────────────────────
        [Column("needs_teams")] public bool NeedsTeams { get; set; }
        [Column("needs_sharepoint")] public bool NeedsSharePoint { get; set; }
        [Column("needs_onedrive")] public bool NeedsOneDrive { get; set; }

        // ── Desktop Office Apps ───────────────────────────────────────────────────
        [Column("needs_office_apps")] public bool NeedsOfficeApps { get; set; } // Word/Excel/PPT desktop
        [Column("needs_word")] public bool NeedsWord { get; set; }
        [Column("needs_excel")] public bool NeedsExcel { get; set; }
        [Column("needs_powerpoint")] public bool NeedsPowerPoint { get; set; }

        // ── Advanced features ─────────────────────────────────────────────────────
        [Column("needs_advanced_analytics")] public bool NeedsAdvancedAnalytics { get; set; } // Power BI Pro
        [Column("needs_advanced_compliance")] public bool NeedsAdvancedCompliance { get; set; } // E3/E5 compliance
        [Column("needs_advanced_security")] public bool NeedsAdvancedSecurity { get; set; } // Defender/E5

        // ── Device management & security add-ons ──────────────────────────────────
        [Column("needs_intune")] public bool NeedsIntune { get; set; } // Microsoft Intune Plan 1
        [Column("needs_defender_endpoint")] public bool NeedsDefenderEndpoint { get; set; } // Defender for Endpoint P1+
        [Column("needs_windows_enterprise")] public bool NeedsWindowsEnterprise { get; set; } // Windows 10/11 Enterprise

        // ── Feature tier summary ──────────────────────────────────────────────────
        // Minimum tier required to satisfy all feature needs
        [Required]
        [MaxLength(50)]
        [Column("minimum_tier")]
        public string MinimumTier { get; set; } = "None";
        // None | F1 | F3 | BusinessBasic | BusinessStandard | BusinessPremium | E1 | E3 | E5

        [Required][Column("computed_at")] public DateTimeOffset ComputedAt { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
        public UserActivityProfile? ActivityProfile { get; set; }
    }
}
