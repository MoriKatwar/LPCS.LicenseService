namespace LPCS.LicenseService.DTOs
{
    public record SuperAdminKPIs(
        int TotalResellers,
        int TotalTenants,
        int TotalUsers,
        int TotalLicenses,
        decimal TotalMonthlySpend,
        decimal TotalPotentialSavings,
        decimal TotalAnnualSavings,
        decimal SavingPercent
    );
}
