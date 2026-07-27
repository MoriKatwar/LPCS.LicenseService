using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Domain
{
    // ── PRICE LIST ITEM ───────────────────────────────────────────────────────────
    // One row per SKU per PriceList.
    // Populated from Partner Center /v1/catalogs or license price sheet.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("price_list_items")]
    [Index(nameof(PriceListId), Name = "idx_pli_list")]
    [Index(nameof(SkuPartNumber), Name = "idx_pli_sku")]
    [Index(nameof(PriceListId), nameof(SkuId), IsUnique = true, Name = "uidx_pli_list_sku")]
    public class PriceListItem
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; }

        [Required]
        [Column("price_list_id")]
        public Guid PriceListId { get; set; }

        /// <summary>Microsoft SKU GUID — e.g. "6fd2c87f-b296-42f0-b197-1e91e994b900" (E3).</summary>
        [Required]
        [MaxLength(512)]
        [Column("sku_id")]
        public string SkuId { get; set; } = null!;

        /// <summary>e.g. "ENTERPRISEPREMIUM".</summary>
        [Required]
        [MaxLength(255)]
        [Column("sku_part_number")]
        public string SkuPartNumber { get; set; } = null!;

        /// <summary>e.g. "Microsoft 365 E3".</summary>
        [MaxLength(512)]
        [Column("product_name")]
        public string? ProductName { get; set; }

        /// <summary>e.g. "Microsoft 365".</summary>
        [MaxLength(255)]
        [Column("product_family")]
        public string? ProductFamily { get; set; }

        /// <summary>e.g. "Enterprise" | "Business" | "Frontline".</summary>
        [MaxLength(100)]
        [Column("segment")]
        public string? Segment { get; set; }

        /// <summary>License term — e.g. "Annual" | "Monthly" | "Trial".</summary>
        [MaxLength(50)]
        [Column("billing_frequency")]
        public string? BillingFrequency { get; set; }

        /// <summary>Microsoft's ERP list price per user per month (before any discount).</summary>
        [Required]
        [Column("list_price", TypeName = "numeric(18,6)")]
        public decimal ListPrice { get; set; }

        /// <summary>Partner/reseller price (what the platform pays Microsoft). May be null if not a CSP item.</summary>
        [Column("partner_price", TypeName = "numeric(18,6)")]
        public decimal? PartnerPrice { get; set; }

        /// <summary>ERP price (Estimated Retail Price) — used as public reference.</summary>
        [Column("erp_price", TypeName = "numeric(18,6)")]
        public decimal? ErpPrice { get; set; }

        [Required]
        [MaxLength(5)]
        [Column("currency_code")]
        public string CurrencyCode { get; set; } = null!;

        [Required]
        [Column("created_at")]
        public DateTimeOffset CreatedAt { get; set; }

        [Required]
        [Column("updated_at")]
        public DateTimeOffset UpdatedAt { get; set; }

        [ForeignKey(nameof(PriceListId))] public PriceList PriceList { get; set; } = null!;
    }
}
