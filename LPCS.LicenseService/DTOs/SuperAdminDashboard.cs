namespace LPCS.LicenseService.DTOs
{
    public record SuperAdminDashboard(
        SuperAdminKPIs KPIs,
        ChartData LicenseDistribution,
        ChartData SavingsTrend,
        ChartData UsersGrowth
    );
}
