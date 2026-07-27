using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // READ-ONLY MIRRORS of ImportService tables
    // All mapped with ExcludeFromMigrations() — owned by ImportService.
    // LicenseService reads these to run the optimization engine.
    // ══════════════════════════════════════════════════════════════════════════════

    [Table("tenant_users")]
    public class TenantUser
    {
        [Key][Column("id")] public Guid Id { get; set; }
        [Column("tenant_id")] public Guid TenantId { get; set; }
        [Column("m365_user_id")] public string M365UserId { get; set; } = null!;
        [Column("display_name")] public string DisplayName { get; set; } = null!;
        [Column("user_principal_name")] public string? UserPrincipalName { get; set; }
        [Column("account_enabled")] public bool AccountEnabled { get; set; }
        [Column("last_sign_in_datetime")] public DateTimeOffset? LastSignInDateTime { get; set; }
        [Column("synced_at")] public DateTimeOffset SyncedAt { get; set; }

        // Navigation — read from ImportService tables
        public UserMailboxUsage? MailboxUsage { get; set; }
        public UserAppActivity? AppActivity { get; set; }
        public UserTeamsActivity? TeamsActivity { get; set; }
        public UserOneDriveUsage? OneDriveUsage { get; set; }
        public UserM365AppDetail? M365AppDetail { get; set; }
        public ICollection<UserLicenseAssignment> LicenseAssignments { get; set; } = new List<UserLicenseAssignment>();

        // Optimization output — written by LicenseService
        public UserActivityProfile? ActivityProfile { get; set; }
        public UserFeatureRequirement? FeatureRequirement { get; set; }
        public UserLicenseRecommendation? LicenseRecommendation { get; set; }
    }

}
