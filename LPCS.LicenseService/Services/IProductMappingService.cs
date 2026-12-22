using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;

namespace LPCS.LicenseService.Services
{
    public interface IProductMappingService
    {
        // ── Components ────────────────────────────────────────────────────────────

        Task<(List<LicenseComponentMap> Items, int Total)> GetComponentsAsync(
            bool? purchasable, string? skuType, string? search, bool? isActive, int page, int limit);

        Task<LicenseComponentMap?> GetBySkuIdAsync(string skuId);

        Task<LicenseComponentMap> CreateComponentAsync(
            CreateComponentRequest request, Guid createdBy);

        Task<LicenseComponentMap> UpdateComponentAsync(
            string skuId, UpdateComponentRequest request, Guid updatedBy);

        Task DeactivateAsync(string skuId, Guid updatedBy);

        // ── Licenses, Bundles & Suites ────────────────────────────────────────────

        Task<(List<LicenseComponentMap> Items, int Total)> GetLicensesAsync(
            string? skuType, string? tier, string? userType, string? search,
            bool? isActive, int page, int limit);

        Task<(List<LicenseComponentMap> Items, int Total)> GetSuitesAsync(
            string? skuType, string? tier, string? search, bool? isActive, int page, int limit);

        Task<LicenseComponentMap> CreateLicenseAsync(
            CreateLicenseRequest request, Guid createdBy);

        Task<LicenseComponentMap> UpdateLicenseAsync(
            string skuId, UpdateLicenseRequest request, Guid updatedBy);

        Task<LicenseComponentMap> AddIncludesAsync(
            string skuId, IEnumerable<string> skuIds, Guid updatedBy);

        Task<LicenseComponentMap> RemoveIncludesAsync(
            string skuId, IEnumerable<string> skuIds, Guid updatedBy);

        // ── Catalog utilities ─────────────────────────────────────────────────────

        Task<List<LicenseComponentMap>> SearchAsync(
            string q, bool? isActive, bool? purchasable, int limit);

        Task<(List<string> DirectIncludes, List<string> TransitiveIncludes)> ResolveTreeAsync(
            string skuId);

        Task<ValidateIncludesResponse> ValidateIncludesAsync(
            string skuId, IEnumerable<string> includes);

        Task<List<LicenseComponentMap>> FindSkusIncludingAsync(string targetSkuId);

        Task<List<string>> FindMissingSkuIdsAsync(IEnumerable<string> ids);

        // ── G-05: Engine ID validation ────────────────────────────────────────────

        /// <summary>
        /// Cross-check all component SkuIds in the catalog against the canonical IDs
        /// used by OptimizationEngine. Returns issues where SkuIds don't match,
        /// causing the engine to silently miss components in the BitSet index.
        /// </summary>
        Task<ValidateEngineResponse> ValidateEngineAsync();
    }
}
