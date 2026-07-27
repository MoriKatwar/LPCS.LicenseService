using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Xml.Linq;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // TENANT LICENCE OVERVIEW — read-only mirror of ImportService tenant_license_overview
    // Populated by ImportService SyncLicensesAsync (subscribedSkus).
    // LicenseService reads this table via ExcludeFromMigrations().
    // ══════════════════════════════════════════════════════════════════════════════
    [Table("tenant_license_overview")]
    [Index(nameof(TenantId), Name = "idx_tlo_tenant")]
    public class TenantLicenseOverview
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Required][Column("tenant_id")] public Guid TenantId { get; set; }

        [Required]
        [MaxLength(512)]
        [Column("sku_id")]
        public string SkuId { get; set; } = null!;

        [Required]
        [MaxLength(255)]
        [Column("sku_part_number")]
        public string SkuPartNumber { get; set; } = null!;

        [MaxLength(255)]
        [Column("product_name")]
        public string? ProductName { get; set; }

        [Column("purchased_units")] public int PurchasedUnits { get; set; }
        [Column("assigned_units")] public int AssignedUnits { get; set; }
        [Column("available_units")] public int AvailableUnits { get; set; }
        [Column("suspended_units")] public int SuspendedUnits { get; set; }
        [Column("warning_units")] public int WarningUnits { get; set; }

        [MaxLength(50)]
        [Column("capability_status")]
        public string? CapabilityStatus { get; set; }

        [Required][Column("synced_at")] public DateTimeOffset SyncedAt { get; set; }
        [Required][Column("created_at")] public DateTimeOffset CreatedAt { get; set; }
        [Required][Column("updated_at")] public DateTimeOffset UpdatedAt { get; set; }
    }
}
