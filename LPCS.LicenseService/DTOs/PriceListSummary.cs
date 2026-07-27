namespace LPCS.LicenseService.DTOs
{
    public record PriceListSummary(
        Guid Id,
        string Period,
        string CountryCode,
        string CurrencyCode,
        DateOnly EffectiveDate,
        bool IsActive,
        DateTimeOffset ImportedAt,
        int ItemCount
    );
}
