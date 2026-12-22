using LPCS.LicenseService.Domain;
using Microsoft.EntityFrameworkCore;

namespace LPCS.LicenseService.Infrastructure
{
    public class LicenseDbContext : DbContext
    {
        public LicenseDbContext(DbContextOptions<LicenseDbContext> options) : base(options) { }

        // ── Read-only mirrors — owned by ImportService ────────────────────────────
        public DbSet<ResellerMirror> Resellers => Set<ResellerMirror>();
        public DbSet<TenantMirror> Tenants => Set<TenantMirror>();   // ← NEW

        // ── Read-only mirror of sku_product_names (owned by LicenseService) ────────
        public DbSet<SkuFeatureMap> SkuFeatureMaps => Set<SkuFeatureMap>();

        // These tables are created and owned by ImportService.
        // LicenseService reads them — never writes or migrates them.
        public DbSet<TenantUser> TenantUsers => Set<TenantUser>();
        public DbSet<TenantLicenseOverview> TenantLicenseOverviews => Set<TenantLicenseOverview>();
        public DbSet<UserLicenseAssignment> UserLicenseAssignments => Set<UserLicenseAssignment>();
        public DbSet<UserMailboxUsage> UserMailboxUsages => Set<UserMailboxUsage>();
        public DbSet<UserAppActivity> UserAppActivities => Set<UserAppActivity>();
        public DbSet<UserTeamsActivity> UserTeamsActivities => Set<UserTeamsActivity>();
        public DbSet<UserOneDriveUsage> UserOneDriveUsages => Set<UserOneDriveUsage>();
        public DbSet<UserM365AppDetail> UserM365AppDetails => Set<UserM365AppDetail>();

        // ── Optimization engine — written by LicenseService ──────────────────────
        public DbSet<UserActivityProfile> UserActivityProfiles => Set<UserActivityProfile>();
        public DbSet<UserFeatureRequirement> UserFeatureRequirements => Set<UserFeatureRequirement>();
        public DbSet<LicenseComponentMap> LicenseComponentMaps => Set<LicenseComponentMap>();
        public DbSet<UserLicenseRecommendation> UserLicenseRecommendations => Set<UserLicenseRecommendation>();
        public DbSet<TenantOptimizationSummary> TenantOptimizationSummaries => Set<TenantOptimizationSummary>();

        // ── Optimization settings — configurable per level ──────────────────────
        public DbSet<OptimizationSettings> OptimizationSettings => Set<OptimizationSettings>();

        // ── Pricing engine — owned by LicenseService ─────────────────────────────
        public DbSet<PriceList> PriceLists => Set<PriceList>();
        public DbSet<PriceListItem> PriceListItems => Set<PriceListItem>();
        public DbSet<ResellerPricingOverride> ResellerPricingOverrides => Set<ResellerPricingOverride>();
        public DbSet<TenantPricingOverride> TenantPricingOverrides => Set<TenantPricingOverride>();
        public DbSet<PartnerCenterToken> PartnerCenterTokens => Set<PartnerCenterToken>();
        public DbSet<SuperAdminPricingOverride> SuperAdminPricingOverrides => Set<SuperAdminPricingOverride>();


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // ── Mark read-only mirrors as excluded from EF migrations ─────────────
            // EF Core knows the schema for navigation / JOIN queries but will never
            // generate CREATE/ALTER/DROP for these tables.
            // Reseller mirror — owned by lpcs_auth, read-only here
            modelBuilder.Entity<ResellerMirror>()
                .ToTable("resellers")
                .ToTable(t => t.ExcludeFromMigrations());

            // NEW — mirrors AuthService's tenants table (read-only, same pattern
            // as ResellerMirror and TenantUser above).
            modelBuilder.Entity<TenantMirror>()
                .ToTable("tenants")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<TenantUser>()
                .ToTable("tenant_users")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<TenantLicenseOverview>()
                .ToTable("tenant_license_overview", t => t.ExcludeFromMigrations());

            modelBuilder.Entity<UserLicenseAssignment>()
                .ToTable("user_license_assignments")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<UserMailboxUsage>()
                .ToTable("user_mailbox_usage")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<UserAppActivity>()
                .ToTable("user_app_activity")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<UserTeamsActivity>()
                .ToTable("user_teams_activity")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<UserOneDriveUsage>()
                .ToTable("user_onedrive_usage")
                .ToTable(t => t.ExcludeFromMigrations());

            modelBuilder.Entity<UserM365AppDetail>()
                .ToTable("user_m365_app_detail")
                .ToTable(t => t.ExcludeFromMigrations());

            // ── TenantUser → usage tables (one-to-one, NoAction — read-only side) ─
            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.MailboxUsage)
                .WithOne(m => m.TenantUser)
                .HasForeignKey<UserMailboxUsage>(m => m.TenantUserId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.AppActivity)
                .WithOne(a => a.TenantUser)
                .HasForeignKey<UserAppActivity>(a => a.TenantUserId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.TeamsActivity)
                .WithOne(t => t.TenantUser)
                .HasForeignKey<UserTeamsActivity>(t => t.TenantUserId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.OneDriveUsage)
                .WithOne(o => o.TenantUser)
                .HasForeignKey<UserOneDriveUsage>(o => o.TenantUserId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.M365AppDetail)
                .WithOne(m => m.TenantUser)
                .HasForeignKey<UserM365AppDetail>(m => m.TenantUserId)
                .OnDelete(DeleteBehavior.NoAction);

            modelBuilder.Entity<TenantUser>()
                .HasMany(u => u.LicenseAssignments)
                .WithOne(l => l.TenantUser)
                .HasForeignKey(l => l.TenantUserId)
                .OnDelete(DeleteBehavior.NoAction);

            // ── TenantUser → optimization tables (one-to-one, Cascade) ───────────
            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.ActivityProfile)
                .WithOne(p => p.TenantUser)
                .HasForeignKey<UserActivityProfile>(p => p.TenantUserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.FeatureRequirement)
                .WithOne(r => r.TenantUser)
                .HasForeignKey<UserFeatureRequirement>(r => r.TenantUserId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TenantUser>()
                .HasOne(u => u.LicenseRecommendation)
                .WithOne(r => r.TenantUser)
                .HasForeignKey<UserLicenseRecommendation>(r => r.TenantUserId)
                .OnDelete(DeleteBehavior.Cascade);

            // ── Isolate cross-nav props between optimization tables ───────────────
            // These nav props are convenience references for in-memory traversal —
            // they do NOT represent a separate FK relationship between the tables.
            // Ignoring them stops EF throwing "dependent side could not be determined".
            modelBuilder.Entity<UserActivityProfile>()
                .Ignore(p => p.FeatureRequirement)
                .Ignore(p => p.LicenseRecommendation);

            modelBuilder.Entity<UserFeatureRequirement>()
                .Ignore(r => r.ActivityProfile);

            modelBuilder.Entity<UserLicenseRecommendation>()
                .Ignore(r => r.ActivityProfile);

            // ── PriceList → PriceListItems (one-to-many, Cascade) ────────────────
            modelBuilder.Entity<PriceList>()
                .HasMany(pl => pl.Items)
                .WithOne(i => i.PriceList)
                .HasForeignKey(i => i.PriceListId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
