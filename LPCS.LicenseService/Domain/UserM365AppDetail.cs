using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    [Table("user_m365_app_detail")]
    public class UserM365AppDetail
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("tenant_user_id")] public Guid TenantUserId { get; set; }

        // Web usage flags
        [Column("outlook_web")] public bool OutlookWeb { get; set; }
        [Column("word_web")] public bool WordWeb { get; set; }
        [Column("excel_web")] public bool ExcelWeb { get; set; }
        [Column("powerpoint_web")] public bool PowerPointWeb { get; set; }
        [Column("onenote_web")] public bool OneNoteWeb { get; set; }
        [Column("teams_web")] public bool TeamsWeb { get; set; }

        // Desktop (Windows) usage flags
        [Column("word_windows")] public bool WordWindows { get; set; }
        [Column("excel_windows")] public bool ExcelWindows { get; set; }
        [Column("powerpoint_windows")] public bool PowerPointWindows { get; set; }
        [Column("onenote_windows")] public bool OneNoteWindows { get; set; }
        [Column("teams_windows")] public bool TeamsWindows { get; set; }
        [Column("outlook_windows")] public bool OutlookWindows { get; set; }

        // Mac usage flags  (from ProPlusUsageUserDetail / getM365AppUserDetail)
        [Column("outlook_mac")] public bool OutlookMac { get; set; }
        [Column("word_mac")] public bool WordMac { get; set; }
        [Column("excel_mac")] public bool ExcelMac { get; set; }
        [Column("powerpoint_mac")] public bool PowerPointMac { get; set; }
        [Column("onenote_mac")] public bool OneNoteMac { get; set; }
        [Column("teams_mac")] public bool TeamsMac { get; set; }

        // Mobile usage flags
        [Column("outlook_mobile")] public bool OutlookMobile { get; set; }
        [Column("word_mobile")] public bool WordMobile { get; set; }
        [Column("excel_mobile")] public bool ExcelMobile { get; set; }
        [Column("powerpoint_mobile")] public bool PowerPointMobile { get; set; }
        [Column("teams_mobile")] public bool TeamsMobile { get; set; }

        [Column("uses_local_office")] public bool UsesLocalOffice { get; set; }
        [Column("last_activity_date")] public DateOnly? LastActivityDate { get; set; }

        // Office activation / version (from Office365ActivationsUserDetail)
        [MaxLength(255)][Column("product_type")] public string? ProductType { get; set; }  // e.g. "Microsoft 365 Apps for Enterprise,VISIO DESKTOP APP"
        [Column("has_visio")] public bool HasVisio { get; set; }  // ProductType contains "VISIO DESKTOP APP"
        [Column("has_project")] public bool HasProject { get; set; }  // ProductType contains "PROJECT"

        // Outlook version (from EmailAppUsageUserDetail)
        [MaxLength(100)][Column("outlook_for_windows")] public string? OutlookForWindows { get; set; }  // e.g. "Outlook 2019", "ProPlus"
        [MaxLength(50)][Column("office_app_version")] public string? OfficeAppVersion { get; set; }  // "Office 2019" | "Office 2016" | "ProPlus" | "None"

        [ForeignKey(nameof(TenantUserId))] public TenantUser TenantUser { get; set; } = null!;
    }
}
