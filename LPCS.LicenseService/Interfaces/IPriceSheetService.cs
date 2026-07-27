using LPCS.LicenseService.DTOs;

namespace LPCS.LicenseService.Interfaces
{
    public interface IPriceSheetService
    {
        /// <summary>
        /// Download and import the Partner Center license price sheet for a given
        /// market and month into price_lists + price_list_items.
        /// Called by super_admin or the monthly scheduled job.
        /// </summary>
        Task<PriceSheetImportResult> ImportPriceSheetAsync(
            string market,
            string currencyCode,
            Guid importedByUserId,
            string? month = null);         // YYYYMM — null = current month
    }
}
