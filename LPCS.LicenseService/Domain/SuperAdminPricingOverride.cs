using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Xml.Linq;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // SUPER ADMIN PRICING OVERRIDE
    //
    // Allows a super admin to set a fixed platform base price per SKU that:
    //   1. Takes priority over price_list_items.list_price (Partner Center import)
    //   2. Is NEVER overwritten by a new price list import
    //   3. Sits below reseller and tenant overrides in the resolution chain
    //
    // Resolution chain (highest → lowest priority):
    //   TenantPricingOverride  → effective price for one tenant
    //   ResellerPricingOverride → effective price for one reseller's tenants
    //   SuperAdminPricingOverride ← NEW — platform base price, beats PriceList
    //   PriceListItem.list_price  → raw Partner Center import price
    //   LicenseComponentMap.erp_commercial → catalog fallback
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("superadmin_pricing_overrides")]
    [Index(nameof(SkuId), IsUnique = true, Name = "uidx_sapo_sku")]
    public class SuperAdminPricingOverride
    {
        [Key]
        [Column("id")]
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Internal SKU ID from license_component_map.sku_id.</summary>
        [Required]
        [MaxLength(512)]
        [Column("sku_id")]
        public string SkuId { get; set; } = null!;

        [MaxLength(255)]
        [Column("sku_part_number")]
        public string? SkuPartNumber { get; set; }

        /// <summary>
        /// Fixed price per user per month set by super admin.
        /// This overrides whatever Partner Center imports as list_price.
        /// Set to null to remove the override and fall back to PriceList.
        /// </summary>
        [Required]
        [Column("override_price", TypeName = "numeric(18,6)")]
        public decimal OverridePrice { get; set; }

        [Required]
        [MaxLength(5)]
        [Column("currency_code")]
        public string CurrencyCode { get; set; } = "EUR";

        /// <summary>Optional reason or note for the override.</summary>
        [MaxLength(500)]
        [Column("notes")]
        public string? Notes { get; set; }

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
}
