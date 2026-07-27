using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    [Table("user_app_activity")]
    public class UserAppActivity
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("tenant_user_id")] public Guid TenantUserId { get; set; }
        [Column("exchange_last_activity_date")] public DateOnly? ExchangeLastActivityDate { get; set; }
        [Column("onedrive_last_activity_date")] public DateOnly? OneDriveLastActivityDate { get; set; }
        [Column("sharepoint_last_activity_date")] public DateOnly? SharePointLastActivityDate { get; set; }
        [Column("teams_last_activity_date")] public DateOnly? TeamsLastActivityDate { get; set; }
        [Column("overall_last_activity_date")] public DateOnly? OverallLastActivityDate { get; set; }
        [Column("has_exchange_license")] public bool HasExchangeLicense { get; set; }
        [Column("has_teams_license")] public bool HasTeamsLicense { get; set; }
        [Column("has_onedrive_license")] public bool HasOneDriveLicense { get; set; }

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
    }

}
