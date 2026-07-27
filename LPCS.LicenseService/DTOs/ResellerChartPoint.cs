namespace LPCS.LicenseService.DTOs
{
    public record ResellerChartPoint(
        string Label,
        decimal Value,
        Guid? TenantId    // null for aggregate/trend points
    );
}
