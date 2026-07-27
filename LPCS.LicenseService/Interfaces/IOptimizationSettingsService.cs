using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;

namespace LPCS.LicenseService.Interfaces
{
    public interface IOptimizationSettingsService
    {
        /// <summary>
        /// Resolve the effective optimization settings for a tenant.
        /// Priority: Tenant → Reseller → Platform (SuperAdmin default).
        /// All nullable fields are filled from the next level up.
        /// </summary>
        Task<ResolvedOptimizationSettings> ResolveAsync(Guid tenantId, Guid resellerId);

        /// <summary>Get all settings rows for a given scope (for admin UI).</summary>
        Task<List<OptimizationSettings>> GetAllAsync(string scope, Guid? scopeId = null);

        /// <summary>Upsert settings for a specific scope + scopeId.</summary>
        Task<OptimizationSettings> UpsertAsync(UpsertOptimizationSettingsRequest request, Guid updatedBy);

        /// <summary>Deactivate (soft-delete) a settings row — reverts to parent level.</summary>
        Task DeactivateAsync(Guid id, Guid updatedBy);
    }
}
