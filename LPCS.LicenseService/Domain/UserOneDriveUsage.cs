using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    [Table("user_onedrive_usage")]
    public class UserOneDriveUsage
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("tenant_user_id")] public Guid TenantUserId { get; set; }
        [Column("user_principal_name")] public string? UserPrincipalName { get; set; }
        [Column("storage_used_gb")] public decimal? StorageUsedGb { get; set; }
        [Column("storage_allocated_gb")] public decimal? StorageAllocatedGb { get; set; }
        [Column("file_count")] public long? FileCount { get; set; }
        [Column("active_file_count")] public long? ActiveFileCount { get; set; }
        [Column("last_activity_date")] public DateOnly? LastActivityDate { get; set; }
        [Column("report_date")] public DateOnly ReportDate { get; set; }
        [Column("report_period")] public int ReportPeriod { get; set; }

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
    }

}
