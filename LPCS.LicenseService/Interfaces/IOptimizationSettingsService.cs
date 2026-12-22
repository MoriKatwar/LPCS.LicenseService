using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;

namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // IOPTIMIZATION SETTINGS SERVICE — hierarchical inheritance interface
    //
    // Resolution priority (highest → lowest):
    //   User → Tenant → Reseller → SuperAdmin → System defaults
    // ══════════════════════════════════════════════════════════════════════════════
    public interface IOptimizationSettingsService
    {
        // ── Resolution (used by OptimizationEngine) ───────────────────────────────

        /// <summary>
        /// Resolve the effective optimization settings for a specific tenant.
        /// Waterfall: Tenant → Reseller → SuperAdmin → System defaults.
        /// Per-user overrides are applied separately by OptimizationEngine
        /// via ResolveForUserAsync or MergeUserOverride.
        /// </summary>
        Task<ResolvedOptimizationSettings> ResolveAsync(Guid tenantId, Guid resellerId);

        /// <summary>
        /// Resolve the effective optimization settings for a specific user.
        /// Waterfall: User → Tenant → Reseller → SuperAdmin → System defaults.
        /// This is the full 5-level resolution used by the engine per-user.
        /// </summary>
        Task<ResolvedOptimizationSettings> ResolveForUserAsync(
            Guid tenantUserId, Guid tenantId, Guid resellerId);

        /// <summary>
        /// Resolve settings AND return the per-field source map.
        /// Used by the admin UI to show which scope each setting comes from.
        /// </summary>
        Task<ResolvedSettingsResponse> ResolveWithSourcesAsync(
            Guid? tenantUserId, Guid tenantId, Guid resellerId);

        // ── CRUD (used by controllers) ────────────────────────────────────────────

        /// <summary>Get the raw settings row for a specific scope + entity.</summary>
        Task<OptimizationSettingsDto?> GetAsync(
            string scope, Guid? resellerId, Guid? tenantId, Guid? userId);

        /// <summary>
        /// Get the raw settings row for a scope, cascading DOWN to parent scopes
        /// (and finally hardcoded system defaults) when no row exists at the
        /// requested scope. Unlike ResolveWithSourcesAsync, this does NOT merge
        /// individual fields across scopes — it returns the first whole row found:
        ///   user → tenant → reseller → superadmin → system defaults
        /// The returned Dto.Scope indicates which level actually supplied it
        /// ("system" when no row exists anywhere in the chain).
        /// </summary>
        Task<OptimizationSettingsDto> GetEffectiveRawAsync(
            string requestedScope, Guid? resellerId, Guid? tenantId, Guid? userId);

        /// <summary>Get all settings rows under a given scope level (for admin UI).</summary>
        Task<List<OptimizationSettingsDto>> GetAllAsync(
            string scope, Guid? scopeEntityId = null);

        /// <summary>
        /// Upsert settings at a specific scope.
        /// Permission enforcement (SuperAdmin/Reseller/Tenant) is handled
        /// at the controller layer — this method trusts the caller.
        /// </summary>
        Task<OptimizationSettingsDto> UpsertAsync(
            UpsertOptimizationSettingsRequest request, Guid updatedBy);

        /// <summary>
        /// Reset (deactivate) settings at a scope level.
        /// After reset, the scope inherits entirely from its parent.
        /// </summary>
        Task DeactivateAsync(Guid id, Guid updatedBy);

        /// <summary>
        /// Copy settings from one scope level down to another.
        /// e.g. push reseller settings to all tenants under that reseller.
        /// </summary>
        Task<int> PropagateDownAsync(
            string fromScope, Guid fromEntityId,
            string toScope, IEnumerable<Guid> toEntityIds,
            Guid updatedBy);
    }
}
