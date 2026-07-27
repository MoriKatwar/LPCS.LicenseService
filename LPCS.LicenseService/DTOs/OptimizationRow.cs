namespace LPCS.LicenseService.DTOs
{
    /// <summary>
    /// One table row on the optimization page.
    /// Columns: User Name | Current License | Current Cost |
    ///          Recommended License | Optimised Cost | Savings
    /// </summary>
    public record OptimizationRow(
        Guid Id,
        string DisplayName,        // Full name — e.g. "John Smith"
        string UserName,           // UPN / email — e.g. john@company.com
        string CurrentLicense,     // e.g. Microsoft 365 E5
        decimal CurrentCost,        // e.g. 45.00 EUR/user/month
        string RecommendedLicense, // e.g. Microsoft 365 E3
        decimal OptimisedCost,      // e.g. 30.00 EUR/user/month
        decimal Savings,            // e.g. 15.00 EUR/user/month
        decimal AnnualSavings,      // Savings × 12
        decimal SavingPercent,      // e.g. 33.3%
        string RecommendationType, // Downgrade | Remove | InactiveUser | AlreadyOptimal
        string Status,             // Pending | Approved | Applied | Dismissed
        string? Reason              // Human-readable explanation
    );
}
