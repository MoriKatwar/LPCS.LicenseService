using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Domain
{
    // ── RESELLER PRICING OVERRIDE ─────────────────────────────────────────────────
    // Reseller admin sets a discount % or fixed price per SKU for all their tenants.
    // Either DiscountPercent OR FixedPrice must be set — not both.
    // When neither is set, the Super Admin list_price applies.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("reseller_pricing_overrides")]
    [Index(nameof(ResellerId), Name = "idx_rpo_reseller")]
    [Index(nameof(ResellerId), nameof(SkuId), IsUnique = true, Name = "uidx_rpo_reseller_sku")]
    public class ResellerPricingOverride
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; }

        [Required]
        [Column("reseller_id")]
        public Guid ResellerId { get; set; }

        /// <summary>Microsoft SKU GUID — must match a sku_id in price_list_items.</summary>
        [Required]
        [MaxLength(512)]
        [Column("sku_id")]
        public string SkuId { get; set; } = null!;

        [MaxLength(255)]
        [Column("sku_part_number")]
        public string? SkuPartNumber { get; set; }

        // ── Override type — use one or the other, never both ─────────────────────

        /// <summary>
        /// Percentage discount off the Super Admin list_price.
        /// e.g. 10.00 = 10% discount → effective price = list_price × (1 - 0.10).
        /// Mutually exclusive with FixedPrice.
        /// </summary>
        [Column("discount_percent", TypeName = "numeric(5,2)")]
        public decimal? DiscountPercent { get; set; }

        /// <summary>
        /// Fixed price per user per month in the reseller's billing currency.
        /// Overrides list_price entirely.
        /// Mutually exclusive with DiscountPercent.
        /// </summary>
        [Column("fixed_price", TypeName = "numeric(18,6)")]
        public decimal? FixedPrice { get; set; }

        [MaxLength(5)]
        [Column("currency_code")]
        public string? CurrencyCode { get; set; }

        /// <summary>Optional note explaining the override reason.</summary>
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
