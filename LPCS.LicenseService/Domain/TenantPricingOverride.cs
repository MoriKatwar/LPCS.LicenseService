using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Domain
{
    // ── TENANT PRICING OVERRIDE ───────────────────────────────────────────────────
    // Tenant admin (or reseller on behalf of tenant) sets discount % or fixed price.
    // Takes priority over both Reseller and Super Admin pricing.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("tenant_pricing_overrides")]
    [Index(nameof(TenantId), Name = "idx_tpo_tenant")]
    [Index(nameof(TenantId), nameof(SkuId), IsUnique = true, Name = "uidx_tpo_tenant_sku")]
    public class TenantPricingOverride
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; }

        [Required]
        [Column("tenant_id")]
        public Guid TenantId { get; set; }

        [Required]
        [Column("reseller_id")]
        public Guid ResellerId { get; set; }                // denormalised for fast reseller-scoped queries

        /// <summary>Microsoft SKU GUID.</summary>
        [Required]
        [MaxLength(512)]
        [Column("sku_id")]
        public string SkuId { get; set; } = null!;

        [MaxLength(255)]
        [Column("sku_part_number")]
        public string? SkuPartNumber { get; set; }

        /// <summary>
        /// Discount percentage off the resolved reseller price (or list price if no reseller override).
        /// Mutually exclusive with FixedPrice.
        /// </summary>
        [Column("discount_percent", TypeName = "numeric(5,2)")]
        public decimal? DiscountPercent { get; set; }

        /// <summary>
        /// Fixed price per user per month — absolute override, ignores all parent prices.
        /// Mutually exclusive with DiscountPercent.
        /// </summary>
        [Column("fixed_price", TypeName = "numeric(18,6)")]
        public decimal? FixedPrice { get; set; }

        [MaxLength(5)]
        [Column("currency_code")]
        public string? CurrencyCode { get; set; }

        [MaxLength(500)]
        [Column("notes")]
        public string? Notes { get; set; }

        [Required]
        [Column("is_active")]
        public bool IsActive { get; set; } = true;

        [Column("valid_from")]
        public DateOnly? ValidFrom { get; set; }

        [Column("valid_to")]
        public DateOnly? ValidTo { get; set; }

        [Required]
        [Column("created_by")]
        public Guid CreatedBy { get; set; }

        [Required]
        [Column("created_at")]
        public DateTimeOffset CreatedAt { get; set; }

        [Required]
        [Column("updated_at")]
        public DateTimeOffset UpdatedAt { get; set; }
    }
}
