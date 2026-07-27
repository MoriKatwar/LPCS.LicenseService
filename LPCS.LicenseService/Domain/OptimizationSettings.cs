using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // OPTIMIZATION SETTINGS — configurable thresholds per level
    //
    // Priority (highest wins):
    //   Tenant   → if a tenant row exists with is_active = true
    //   Reseller → if a reseller row exists with is_active = true
    //   SuperAdmin → the platform-wide default (scope = 'platform', always exists)
    //
    // Each row is scoped to exactly one level via nullable FK columns:
    //   scope = 'platform'  → tenant_id = null, reseller_id = null  (super admin default)
    //   scope = 'reseller'  → reseller_id set, tenant_id = null
    //   scope = 'tenant'    → tenant_id set,   reseller_id = null
    //
    // Settings covered:
    //   Exchange plan thresholds  — mailbox size boundaries for Kiosk / Plan1 / Plan2
    //   Activity thresholds       — days-since-last-activity for Active / Idle / Inactive
    //   Inactivity action         — what to recommend for inactive users
    //
    // All threshold fields are nullable — null means "inherit from parent level".
    // The resolver fills nulls from the next level up (Tenant → Reseller → Platform).
    // ══════════════════════════════════════════════════════════════════════════════

    [Table("optimization_settings")]
    [Index(nameof(Scope), Name = "idx_os_scope")]
    [Index(nameof(ResellerId), Name = "idx_os_reseller")]
    [Index(nameof(TenantId), Name = "idx_os_tenant")]
    public class OptimizationSettings
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; }

        /// <summary>"platform" | "reseller" | "tenant"</summary>
        [Required]
        [MaxLength(20)]
        [Column("scope")]
        public string Scope { get; set; } = "platform";

        /// <summary>Null for platform and tenant scope rows.</summary>
        [Column("reseller_id")]
        public Guid? ResellerId { get; set; }

        /// <summary>Null for platform and reseller scope rows.</summary>
        [Column("tenant_id")]
        public Guid? TenantId { get; set; }

        // ── Exchange plan thresholds ──────────────────────────────────────────────
        // Mailbox < KioskMaxGb              → Exchange Kiosk
        // KioskMaxGb ≤ mailbox < Plan1MaxGb → Exchange Plan 1
        // mailbox ≥ Plan1MaxGb              → Exchange Plan 2
        // Null = inherit from parent level. Platform defaults: 2 GB / 50 GB.

        [Column("exchange_kiosk_max_gb", TypeName = "numeric(8,2)")]
        public decimal? ExchangeKioskMaxGb { get; set; }

        [Column("exchange_plan1_max_gb", TypeName = "numeric(8,2)")]
        public decimal? ExchangePlan1MaxGb { get; set; }

        // ── Activity thresholds ───────────────────────────────────────────────────
        // Days since last M365 activity across all products.
        // 0 – ActiveThresholdDays           → Active
        // ActiveThresholdDays – IdleThresholdDays → Idle
        // > IdleThresholdDays               → Inactive
        // Platform defaults: 30 days active, 90 days idle.

        [Column("active_threshold_days")]
        public int? ActiveThresholdDays { get; set; }

        [Column("idle_threshold_days")]
        public int? IdleThresholdDays { get; set; }

        /// <summary>
        /// Days since last activity below which a user is classified LongIdle.
        /// LongIdle is treated the same as Inactive by the engine.
        /// Platform default: 180 days.
        /// </summary>
        [Column("long_idle_threshold_days")]
        public int? LongIdleThresholdDays { get; set; }

        // ── Inactivity action ─────────────────────────────────────────────────────
        // What recommendation to generate for Inactive users.
        // "Remove"   = recommend removing the license entirely
        // "Downgrade"= recommend downgrading to cheapest available SKU
        // "Flag"     = flag for manual review, no automatic recommendation
        // Platform default: "Downgrade"

        [MaxLength(20)]
        [Column("inactive_user_action")]
        public string? InactiveUserAction { get; set; }

        // ── Frontline / Kiosk override ────────────────────────────────────────────
        // When true, users with no desktop Office usage are recommended F-tier SKUs
        // instead of E-tier even if their current SKU is E-tier.
        // Platform default: true

        [Column("allow_frontline_downgrade")]
        public bool? AllowFrontlineDowngrade { get; set; }

        // ── Minimum license floor ─────────────────────────────────────────────────
        // Never recommend a SKU cheaper than this tier, regardless of usage.
        // e.g. "BusinessBasic" = don't recommend F1 for business users.
        // Null = no floor (recommend cheapest valid SKU).

        [MaxLength(50)]
        [Column("minimum_tier_floor")]
        public string? MinimumTierFloor { get; set; }

        // ── Tenant segment ────────────────────────────────────────────────────────
        // Commercial | Charity — stored at tenant scope to drive ERP price selection.
        // Null at platform/reseller scope (segment is per-tenant, not per-reseller).
        [MaxLength(20)]
        [Column("tenant_type")]
        public string? TenantType { get; set; }

        [Required]
        [Column("is_active")]
        public bool IsActive { get; set; } = true;

        [Required]
        [Column("created_by")]
        public Guid CreatedBy { get; set; }

        [Required]
        [Column("updated_by")]
        public Guid UpdatedBy { get; set; }

        [Required]
        [Column("created_at")]
        public DateTimeOffset CreatedAt { get; set; }

        [Required]
        [Column("updated_at")]
        public DateTimeOffset UpdatedAt { get; set; }
    }

    // ── Resolved settings — returned by IOptimizationSettingsService ──────────────
    // All fields are non-nullable — nulls have been filled from parent levels.

    public class ResolvedOptimizationSettings
    {
        public decimal ExchangeKioskMaxGb { get; set; } = 2m;
        public decimal ExchangePlan1MaxGb { get; set; } = 50m;
        public int ActiveThresholdDays { get; set; } = 30;
        public int IdleThresholdDays { get; set; } = 90;
        /// <summary>Last sign-in ≤ this → LongIdle (treated as inactive by engine). Default 180.</summary>
        public int LongIdleThresholdDays { get; set; } = 180;
        public string InactiveUserAction { get; set; } = "Downgrade";
        public bool AllowFrontlineDowngrade { get; set; } = true;
        public string? MinimumTierFloor { get; set; } = null;
        /// <summary>Commercial | Charity — controls ERP price selection in engine.</summary>
        public string? TenantType { get; set; } = null;

        /// <summary>Which level these settings were resolved from.</summary>
        public string ResolvedFrom { get; set; } = "platform";

        // ── Helper — maps mailbox size to Exchange plan using resolved thresholds ──
        public string? DetermineExchangePlan(decimal? sizeGb) => sizeGb switch
        {
            null => null,
            _ when sizeGb < ExchangeKioskMaxGb => "Kiosk",
            _ when sizeGb >= ExchangeKioskMaxGb
                 && sizeGb < ExchangePlan1MaxGb => "Plan1",
            _ => "Plan2"
        };

        // ── Helper — maps days-inactive to activity status ────────────────────────
        public string DetermineActivityStatus(int? daysSinceLastActivity) =>
            daysSinceLastActivity switch
            {
                null => "Inactive",
                _ when daysSinceLastActivity <= ActiveThresholdDays => "Active",
                _ when daysSinceLastActivity <= IdleThresholdDays => "Idle",
                _ when daysSinceLastActivity <= LongIdleThresholdDays => "LongIdle",
                _ => "Inactive"
            };
    }
}
