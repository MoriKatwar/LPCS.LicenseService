using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace LPCS.LicenseService.Domain
{
    // ══════════════════════════════════════════════════════════════════════════════
    // TENANT MIRROR — read-only mirror of the tenants table.
    //
    // Owned by LPCS.AuthService — LicenseDbContext reads it, never writes or
    // migrates it. Same pattern already used for ResellerMirror and TenantUser
    // in this same DbContext.
    //
    // WHY THIS WAS MISSING: LicenseDbContext previously had no way to resolve
    // "which tenants belong to this reseller" at all — ResellerDashboardController
    // accepted resellerId as a route parameter but had nothing to actually filter
    // TenantOptimizationSummaries/TenantUsers by, since those tables carry
    // TenantId but not ResellerId. This caused GetDashboard/GetTenants/GetReports
    // to return UNFILTERED, platform-wide data regardless of which reseller
    // called them — a cross-reseller data leak.
    // ══════════════════════════════════════════════════════════════════════════════

    public class TenantMirror
    {
        [Key][Column("id")] public Guid Id { get; set; }

        [Column("name")] public string Name { get; set; } = null!;

        [Column("reseller_id")] public Guid? ResellerId { get; set; }

        [Column("parent_tenant_id")] public Guid? ParentTenantId { get; set; }

        [Column("tenant_type")] public string? TenantType { get; set; }

        [Column("is_active")] public bool IsActive { get; set; }
    }
}