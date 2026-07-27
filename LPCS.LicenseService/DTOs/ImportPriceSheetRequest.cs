namespace LPCS.LicenseService.DTOs
{
    // ── Request / Response DTOs ───────────────────────────────────────────────────

    public record ImportPriceSheetRequest(
        /// <summary>ISO country code — e.g. "US", "GB", "NL".</summary>
        string Market,
        /// <summary>ISO currency code — e.g. "USD", "GBP", "EUR".</summary>
        string CurrencyCode,
        /// <summary>Optional month in YYYYMM format for historical import. Null = current month.</summary>
        string? Month
    );
}
