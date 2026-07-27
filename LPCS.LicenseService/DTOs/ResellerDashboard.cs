namespace LPCS.LicenseService.DTOs
{
    public record ResellerDashboard(
        Guid ResellerId,
        // KPI tiles
        int TotalTenants,
        int TotalUsers,
        decimal MonthlySpend,
        decimal SavingsPotential,
        decimal SavingPercent,
        // Charts
        List<ResellerChartPoint> TenantWiseSpend,   // bar chart — top 10 tenants by spend
        List<ResellerChartPoint> SavingsTrend        // line chart — monthly savings last 6 months
    );
}
