using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // READ-ONLY MIRROR of ImportService tenant_users table.
    //
    // DDL is owned by ImportService — this class must be registered with
    // ExcludeFromMigrations() in LicenseDbContext.OnModelCreating():
    //
    //   modelBuilder.Entity<TenantUser>().ToTable("tenant_users", t => t.ExcludeFromMigrations());
    //
    // LicenseService reads TenantUser records (including override_* columns)
    // during OptimizationEngine.RunForTenantAsync(). It never writes to this table.
    //
    // Override columns are read by OptimizationEngine.MergeUserOverride()
    // during the per-user processing loop.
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

        // ── Per-user override columns (reseller-managed, written by ImportService) ─
        // Null = inherit from resolved tenant settings.
        // Read-only from LicenseService perspective.

        [Column("override_exchange_kiosk_max_gb", TypeName = "numeric(8,2)")]
        public decimal? OverrideExchangeKioskMaxGb { get; set; }

        [Column("override_exchange_plan1_max_gb", TypeName = "numeric(8,2)")]
        public decimal? OverrideExchangePlan1MaxGb { get; set; }

        [Column("override_onedrive_kiosk_max_gb", TypeName = "numeric(10,2)")]
        public decimal? OverrideOneDriveKioskMaxGb { get; set; }

        [Column("override_onedrive_plan1_max_gb", TypeName = "numeric(10,2)")]
        public decimal? OverrideOneDrivePlan1MaxGb { get; set; }

        [MaxLength(10)][Column("override_defender_endpoint")] public string? OverrideDefenderEndpoint { get; set; }
        [MaxLength(10)][Column("override_defender_office365")] public string? OverrideDefenderOffice365 { get; set; }
        [MaxLength(10)][Column("override_entra_id")] public string? OverrideEntraId { get; set; }
        [MaxLength(10)][Column("override_intune")] public string? OverrideIntune { get; set; }
        //[Column("override_windows_enterprise")] public bool? OverrideWindowsEnterprise { get; set; }
        //[Column("override_sharepoint_usage")] public bool? OverrideSharePointUsage { get; set; }

        /// <summary>
        /// GAP 2 FIX: Windows Enterprise detection override for this user.
        /// "Auto"|"Ignore"|"Required". Null = inherit from tenant.
        /// </summary>
        [MaxLength(10)]
        [Column("override_windows_enterprise")]
        public string? OverrideWindowsEnterprise { get; set; }

        /// <summary>
        /// GAP 2 FIX: SharePoint usage detection override for this user.
        /// "Auto"|"Ignore"|"Required". Null = inherit from tenant.
        /// </summary>
        [MaxLength(10)]
        [Column("override_sharepoint_usage")]
        public string? OverrideSharePointUsage { get; set; }


        [Column("override_information_protection")] public bool? OverrideInformationProtection { get; set; }
        [Column("override_insider_risk_management")] public bool? OverrideInsiderRiskManagement { get; set; }
        [Column("override_ediscovery_audit")] public bool? OverrideEDiscoveryAudit { get; set; }
        [Column("override_local_office_usage")] public bool? OverrideLocalOfficeUsage { get; set; }

        // ── UserType override ──────────────────────────────────────────────────────
        /// <summary>
        /// Force the UserType classification for this user.
        /// "E" = E-tier (Enterprise/Business); "F" = F-tier (Frontline/Kiosk).
        /// Null = engine computes from activity data.
        /// Reseller-managed only.
        /// </summary>
        [MaxLength(10)]
        [Column("override_user_type")]
        public string? OverrideUserType { get; set; }

        // ── Navigation properties ─────────────────────────────────────────────────
        public UserMailboxUsage? MailboxUsage { get; set; }
        public UserAppActivity? AppActivity { get; set; }
        public UserTeamsActivity? TeamsActivity { get; set; }
        public UserOneDriveUsage? OneDriveUsage { get; set; }
        public UserM365AppDetail? M365AppDetail { get; set; }
        public ICollection<UserLicenseAssignment> LicenseAssignments { get; set; } = new List<UserLicenseAssignment>();
        public UserActivityProfile? ActivityProfile { get; set; }
        public UserFeatureRequirement? FeatureRequirement { get; set; }
        public UserLicenseRecommendation? LicenseRecommendation { get; set; }
    }
}
