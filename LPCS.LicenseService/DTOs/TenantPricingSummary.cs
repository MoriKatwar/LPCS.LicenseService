using LPCS.LicenseService.Domain;

namespace LPCS.LicenseService.DTOs
{
    // ── Pricing Summary ───────────────────────────────────────────────────────────

    public class TenantPricingSummary
    {
        public Guid TenantId { get; set; }
        public Guid ResellerId { get; set; }
        public string CountryCode { get; set; } = null!;
        public string CurrencyCode { get; set; } = null!;
        public decimal CurrentMonthlySpend { get; set; }
        public decimal CurrentAnnualSpend { get; set; }
        public decimal RecommendedMonthly { get; set; }
        public decimal RecommendedAnnual { get; set; }
        public decimal PotentialMonthlySaving { get; set; }
        public decimal PotentialAnnualSaving { get; set; }
        public decimal SavingPercent { get; set; }
        public List<EffectivePriceResult> EffectivePrices { get; set; } = new();
        public DateTimeOffset ComputedAt { get; set; }
    }
}
