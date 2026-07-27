using LPCS.LicenseService.Domain;

namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // STEPS 3-5 — OPTIMIZATION ENGINE
    //
    // Step 3 — Map features → candidate SKUs
    //   Uses CatalogResolver to find all purchasable SKUs from license_component_map
    //   that satisfy the user's UserFeatureRequirement. Filters by:
    //     - Purchasable = true
    //     - Satisfies all required feature flags
    //     - Prerequisites met (requires_json) given the user's current SKUs
    //     - Respects MinimumTierFloor from OptimizationSettings
    //     - Respects AllowFrontlineDowngrade setting
    //
    // Step 4 — Select cheapest valid SKU
    //   From the candidate set, picks the one with the lowest ErpCommercial price.
    //   Resolves the actual price via PricingService (tenant→reseller→platform).
    //
    // Step 5 — Calculate savings
    //   MonthlySaving  = CurrentMonthlyCost − RecommendedMonthlyCost
    //   AnnualSaving   = MonthlySaving × 12
    //   SavingPercent  = (MonthlySaving / CurrentMonthlyCost) × 100
    //
    // Writes UserLicenseRecommendation for each user and TenantOptimizationSummary.
    // ══════════════════════════════════════════════════════════════════════════════

    public interface IOptimizationEngine
    {
        Task<TenantOptimizationSummary> RunForTenantAsync(
            Guid tenantId, Guid resellerId,
            string countryCode = "EU",
            string currencyCode = "EUR");
    }
}
