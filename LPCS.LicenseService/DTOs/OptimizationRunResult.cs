namespace LPCS.LicenseService.DTOs
{
    public class OptimizationRunResult
    {
        public Guid TenantId { get; set; }
        public int TotalUsersAnalyzed { get; set; }
        public int UsersWithSavings { get; set; }
        public int InactiveUsers { get; set; }
        public int DowngradeCandidates { get; set; }
        public int AlreadyOptimal { get; set; }
        public decimal TotalMonthlySaving { get; set; }
        public decimal TotalAnnualSaving { get; set; }
        public decimal CurrentMonthlySpend { get; set; }
        public decimal SavingPercent { get; set; }
        public string CurrencyCode { get; set; } = "EUR";
        public DateTimeOffset ComputedAt { get; set; }
        public long ElapsedMs { get; set; }
    }

}
