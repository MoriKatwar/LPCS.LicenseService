using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;

namespace LPCS.LicenseService.Interfaces
{
    public interface IPricingService
    {
        /// <summary>
        /// Resolve the effective price for a single SKU for a given tenant.
        /// Priority: Tenant override → Reseller override → Super Admin list price.
        /// </summary>
        Task<EffectivePriceResult?> GetEffectivePriceAsync(
            Guid tenantId,
            Guid resellerId,
            string skuId,
            string countryCode = "NL",
            string currencyCode = "EUR");

        /// <summary>
        /// Resolve effective prices for all SKUs assigned to a tenant.
        /// Returns one EffectivePriceResult per distinct SKU.
        /// </summary>
        Task<List<EffectivePriceResult>> GetEffectivePricesForTenantAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "NL",
            string currencyCode = "EUR");

        /// <summary>
        /// Calculate the monthly cost for a tenant given their current license assignments
        /// at each pricing level, and the potential saving if recommendations are applied.
        /// </summary>
        Task<TenantPricingSummary> GetTenantPricingSummaryAsync(
            Guid tenantId,
            Guid resellerId,
            string countryCode = "NL",
            string currencyCode = "EUR");
    }
}
