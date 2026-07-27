using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEP 3 — LICENSE COMPONENT MAP  (catalog — not per user)
    //
    // Mirrors the structure of catalog.yaml exactly:
    //   sku_id          = catalog sku.id  (internal identifier, e.g. "M365_E3")
    //   sku_type        = Component | Bundle | Business | Suite
    //   user_type       = null (standard) | "F" (frontline)
    //   aliases_json    = JSON array of Partner Center IDs + display name aliases
    //   includes_json   = JSON array of direct child sku_ids (one level only)
    //   requires_json   = JSON object { anyOf: [[...]] } — prerequisite rules
    //   erp_commercial  = catalog priceERP.commercial (EUR/user/month)
    //   erp_charity     = catalog priceERP.charity (EUR/user/month, null if not available)
    //   max_qty         = 0 = unlimited, 300 = Business tier cap
    //   purchasable     = false for non-purchasable components (e.g. NonPurch_Apps_Mobile)
    //
    // Populated once by LicenseCatalogSeeder. Updated when catalog.yaml changes.
    // The optimization engine resolves the full include tree at runtime using
    // CatalogResolver.GetAllIncludes(skuId) — not stored as flat flags.
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("license_component_map")]
    [Index(nameof(SkuId), IsUnique = true, Name = "uidx_lcm_sku_id")]
    [Index(nameof(SkuType), Name = "idx_lcm_type")]
    public class LicenseComponentMap
    {
        [Key][Column("id")] public Guid Id { get; set; }

        /// <summary>Internal catalog identifier — e.g. "M365_E3", "EXCHANGESTANDARD".</summary>
        [Required]
        [MaxLength(100)]
        [Column("sku_id")]
        public string SkuId { get; set; } = null!;

        /// <summary>Human-readable name — e.g. "Microsoft 365 E3".</summary>
        [Required]
        [MaxLength(255)]
        [Column("product_name")]
        public string ProductName { get; set; } = null!;

        /// <summary>Component | Bundle | Business | Suite</summary>
        [Required]
        [MaxLength(50)]
        [Column("sku_type")]
        public string SkuType { get; set; } = null!;

        /// <summary>Tier classification — F1 | F3 | E1 | E3 | E5 | BusinessBasic | BusinessStandard | BusinessPremium | Component</summary>
        [Required]
        [MaxLength(50)]
        [Column("tier")]
        public string Tier { get; set; } = null!;

        /// <summary>null = standard user; "F" = frontline worker SKU.</summary>
        [MaxLength(10)]
        [Column("user_type")]
        public string? UserType { get; set; }

        /// <summary>0 = unlimited; 300 = Business tier cap.</summary>
        [Column("max_qty")]
        public int MaxQty { get; set; } = 0;

        /// <summary>False for internal non-purchasable components (e.g. NonPurch_Apps_Mobile).</summary>
        [Column("purchasable")]
        public bool Purchasable { get; set; } = true;

        /// <summary>
        /// JSON array of Partner Center product/sku ID aliases and display name aliases.
        /// e.g. ["cfq7ttc0lflx/0001", "cfq7ttc0lflx/001g", "Microsoft 365 E3 (Non-Profit Pricing)"]
        /// </summary>
        [Column("aliases_json", TypeName = "jsonb")]
        public string? AliasesJson { get; set; }

        /// <summary>
        /// JSON array of direct child sku_ids from catalog.yaml includes field (one level only).
        /// The full transitive closure is computed at runtime by CatalogResolver.
        /// e.g. ["M365_E3_EEA", "Microsoft_Teams_EEA_New"]
        /// </summary>
        [Column("includes_json", TypeName = "jsonb")]
        public string? IncludesJson { get; set; }

        /// <summary>
        /// JSON prerequisite rules from catalog.yaml requires field.
        /// e.g. { "anyOf": [["M365_E3"], ["O365_E3", "EMS_E3"]] }
        /// Null if no prerequisite required.
        /// </summary>
        [Column("requires_json", TypeName = "jsonb")]
        public string? RequiresJson { get; set; }

        /// <summary>ERP commercial price per user per month (EUR). 0 for free SKUs.</summary>
        [Column("erp_commercial", TypeName = "numeric(10,4)")]
        public decimal ErpCommercial { get; set; }

        /// <summary>Nonprofit/charity price per user per month (EUR). Null if not available.</summary>
        [Column("erp_charity", TypeName = "numeric(10,4)")]
        public decimal? ErpCharity { get; set; }

        [Column("is_active")] public bool IsActive { get; set; } = true;
        [Column("sort_order")] public int SortOrder { get; set; } = 0;

        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    }
}
