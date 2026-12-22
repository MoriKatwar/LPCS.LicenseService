using LPCS.LicenseService.Domain;

namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // PRICE RESOLUTION SERVICE
    //
    // Extracted from OptimizationEngine.BuildPriceMapAsync so any consumer that
    // needs the fully-resolved (Tenant/Reseller/SuperAdmin override → price
    // list → ERP fallback) price map can build one — not just the main
    // optimization run.
    //
    // WHY THIS EXISTS: FeatureMapper.MapTenantFeaturesAsync also runs a
    // FindCheapest pass (to derive MinimumTier), and needs an OptimizationRequest
    // with a PriceMap just like OptimizationEngine does. Before this extraction,
    // BuildPriceMapAsync was private to OptimizationEngine, so FeatureMapper had
    // no way to build a correctly-resolved price map — it either couldn't compile
    // once PriceMap became required, or (if it had its own copy) risked drifting
    // out of sync with OptimizationEngine's pricing logic over time.
    //
    // Register in DI as scoped: builder.Services.AddScoped<IPriceResolutionService, PriceResolutionService>();
    // ══════════════════════════════════════════════════════════════════════════════

    public interface IPriceResolutionService
    {
        /// <summary>
        /// Resolves Annual price per purchasable SkuId via the 5-level waterfall:
        /// TenantOverride → ResellerOverride → SuperAdminOverride → PriceListItems
        /// → ERP fallback. A SkuId with no resolvable price at any level is
        /// simply absent from the returned dictionary (never a 0-valued entry
        /// unless a price genuinely resolved to €0 via an active override or
        /// a published price-list row).
        /// </summary>
        Task<Dictionary<string, decimal>> BuildPriceMapAsync(
            List<LicenseComponentMap> catalog,
            Guid tenantId,
            Guid resellerId,
            string countryCode,
            string currencyCode,
            string segment);   // "Commercial" | "Charity" | "Education"
    }
}
