namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESPONSE MODELS — Licence Usage Report
    // ══════════════════════════════════════════════════════════════════════════════

    public record LicenseUsageReport(
        Guid TenantId,
        string CurrencyCode,
        DateTimeOffset ReportGeneratedAt,

        // SKU inventory
        List<LicenseSkuRow> Licences,
        LicenseTotals Totals,
        LicenseAlerts Alerts,

        // Distribution analysis
        ExchangePlanDistribution ExchangePlans,
        UserTypeSplit UserTypeSplit,

        // Per-user detail (paginated)
        List<UserLicenseDetail> UserDetails,
        int UserTotal, int UserPage, int UserLimit, int UserPages
    );

    public record LicenseSkuRow(
        string SkuId,
        string SkuPartNumber,
        string ProductName,
        int PurchasedUnits,
        int AssignedUnits,
        int AvailableUnits,
        int SuspendedUnits,
        int WarningUnits,
        string CapabilityStatus,          // Enabled | Warning | Suspended
        decimal UnitPrice,
        decimal AssignedMonthlyCost,       // UnitPrice × AssignedUnits
        decimal AssignedAnnualCost,
        decimal PurchasedMonthlyCost,      // UnitPrice × PurchasedUnits (total contracted)
        decimal WastedMonthlyCost,         // UnitPrice × AvailableUnits (unassigned waste)
        decimal WastedAnnualCost,
        decimal UtilisationPercent,        // AssignedUnits / PurchasedUnits × 100
        string CurrencyCode,
        string? PriceSourceLevel,          // TenantOverride | ResellerOverride | PriceList | CatalogERP
        DateTimeOffset SyncedAt
    );

    public record LicenseTotals(
        int TotalSkus,
        int TotalPurchased,
        int TotalAssigned,
        int TotalAvailable,
        int TotalSuspended,
        decimal OverallUtilisationPct,
        decimal TotalMonthlySpend,
        decimal TotalAnnualSpend,
        decimal TotalWastedMonthly,
        decimal TotalWastedAnnual,
        string CurrencyCode
    );

    public record LicenseAlerts(
        List<SkuAlert> SuspendedSkus,
        List<SkuAlert> WarningSkus,
        List<SkuAlert> OverAssignedSkus,
        List<SkuAlert> UnderUsedSkus      // < 70% utilised with ≥ 5 purchased units
    );

    public record SkuAlert(
        string SkuPartNumber,
        string ProductName,
        string AlertReason,
        int Units
    );

    public record ExchangePlanDistribution(
        int KioskCount,      // mailbox < KioskMaxGb
        int Plan1Count,      // KioskMaxGb – Plan1MaxGb
        int Plan2Count,      // > Plan1MaxGb
        int TotalMailboxes,
        decimal TotalMailboxGb,
        decimal AvgMailboxGb
    );

    public record UserTypeSplit(
        int ETierCount,         // users with at least one E/Business licence
        int FTierCount,         // users with only Frontline licences
        int UnlicensedCount,    // active accounts with no licence
        int TotalActiveUsers
    );

    public record UserLicenseDetail(
        Guid TenantUserId,
        string DisplayName,
        string? UserPrincipalName,
        bool AccountEnabled,
        List<AssignedLicense> Licenses
    );

    public record AssignedLicense(
        string SkuId,
        string SkuPartNumber,
        string ProductName,
        string AssignmentStatus
    );

    public record ReportError(string Error);
}
