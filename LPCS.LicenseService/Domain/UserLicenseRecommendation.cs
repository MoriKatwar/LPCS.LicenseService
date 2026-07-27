using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 4 + 5 — USER LICENSE RECOMMENDATION
    // Written by OptimizationEngine combining Steps 3-5:
    //   Step 3: maps user features → candidate SKUs
    //   Step 4: selects cheapest SKU that satisfies all requirements
    //   Step 5: calculates monthly and annual savings vs current assignment
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("user_license_recommendations")]
    [Index(nameof(TenantId), Name = "idx_ulrec_tenant")]
    [Index(nameof(TenantUserId), Name = "idx_ulrec_user")]
    [Index(nameof(Status), Name = "idx_ulrec_status")]
    public class UserLicenseRecommendation
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Required][Column("tenant_id")] public Guid TenantId { get; set; }
        [Required][Column("tenant_user_id")] public Guid TenantUserId { get; set; }

        [MaxLength(255)]
        [Column("user_principal_name")]
        public string? UserPrincipalName { get; set; }

        // ── Current state ─────────────────────────────────────────────────────────
        [MaxLength(512)]
        [Column("current_sku_part_number")]
        public string? CurrentSkuPartNumber { get; set; }   // highest-value SKU currently assigned

        [MaxLength(255)]
        [Column("current_product_name")]
        public string? CurrentProductName { get; set; }

        [Column("current_monthly_cost", TypeName = "numeric(10,4)")]
        public decimal? CurrentMonthlyCost { get; set; }    // per-user monthly price of current SKU

        // ── Recommended state (Step 4: cheapest valid SKU) ────────────────────────
        [MaxLength(512)]
        [Column("recommended_sku_part_number")]
        public string? RecommendedSkuPartNumber { get; set; }

        [MaxLength(255)]
        [Column("recommended_product_name")]
        public string? RecommendedProductName { get; set; }

        [Column("recommended_monthly_cost", TypeName = "numeric(10,4)")]
        public decimal? RecommendedMonthlyCost { get; set; }

        // ── Savings (Step 5) ──────────────────────────────────────────────────────
        [Column("monthly_saving", TypeName = "numeric(10,4)")]
        public decimal MonthlySaving { get; set; } = 0;     // current - recommended per user/month

        [Column("annual_saving", TypeName = "numeric(10,4)")]
        public decimal AnnualSaving { get; set; } = 0;      // monthly_saving × 12

        [Column("saving_percent", TypeName = "numeric(5,2)")]
        public decimal SavingPercent { get; set; } = 0;     // (saving / current) × 100

        // ── Recommendation type ───────────────────────────────────────────────────
        [Required]
        [MaxLength(50)]
        [Column("recommendation_type")]
        public string RecommendationType { get; set; } = "NoChange";
        // Downgrade | Remove | NoChange | AlreadyOptimal | InactiveUser

        // ── Human-readable reason ─────────────────────────────────────────────────
        [Column("reason")]
        public string? Reason { get; set; }
        // e.g. "User only uses Exchange and Teams — E3 can be replaced with F3"

        // ── Status ────────────────────────────────────────────────────────────────
        [Required]
        [MaxLength(30)]
        [Column("status")]
        public string Status { get; set; } = "Pending";     // Pending | Approved | Applied | Dismissed

        [Column("approved_at")] public DateTimeOffset? ApprovedAt { get; set; }
        [Column("applied_at")] public DateTimeOffset? AppliedAt { get; set; }
        [Column("dismissed_at")] public DateTimeOffset? DismissedAt { get; set; }

        [Column("approved_by")] public Guid? ApprovedBy { get; set; }
        [Column("dismissed_by")] public Guid? DismissedBy { get; set; }

        [Column("price_with_business", TypeName = "numeric(18,6)")]
        public decimal? PriceWithBusiness { get; set; }

        [Column("price_without_business", TypeName = "numeric(18,6)")]
        public decimal? PriceWithoutBusiness { get; set; }

        [MaxLength(500)]
        [Column("dropped_requirements")]
        public string? DroppedRequirements { get; set; }

        [Required][Column("computed_at")] public DateTimeOffset ComputedAt { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
        public UserActivityProfile? ActivityProfile { get; set; }
    }

}
