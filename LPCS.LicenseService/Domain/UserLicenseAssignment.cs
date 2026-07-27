using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    [Table("user_license_assignments")]
    public class UserLicenseAssignment
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("tenant_user_id")] public Guid TenantUserId { get; set; }
        [Column("sku_id")] public string SkuId { get; set; } = null!;
        [Column("sku_part_number")] public string SkuPartNumber { get; set; } = null!;
        [Column("product_name")] public string? ProductName { get; set; }
        [Column("assignment_status")] public string? AssignmentStatus { get; set; }

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
    }
}
