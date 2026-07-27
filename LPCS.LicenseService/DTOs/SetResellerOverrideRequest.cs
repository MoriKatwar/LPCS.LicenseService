namespace LPCS.LicenseService.DTOs
{
    public record SetResellerOverrideRequest(
        Guid ResellerId,
        string SkuId,
        decimal? DiscountPercent = null,
        decimal? FixedPrice = null,
        string? Notes = null,
        DateOnly? ValidFrom = null,
        DateOnly? ValidTo = null
    );
}
