namespace LPCS.LicenseService.DTOs
{
    public record PricingOverrideItem(
        Guid Id,
        Guid ResellerId,
        decimal? DiscountPercent,
        decimal? FixedPrice,
        string? Notes,
        DateOnly? ValidFrom,
        DateOnly? ValidTo,
        bool IsActive
    );
}
