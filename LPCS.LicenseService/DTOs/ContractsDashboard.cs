namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // RESPONSE MODELS — Contracts Dashboard
    // ══════════════════════════════════════════════════════════════════════════════

    public record ContractsDashboard(
        Guid TenantId,
        string CurrencyCode,
        List<ContractSkuItem> Licences,
        ContractTotals Totals,
        ContractAlerts Alerts
    );

    public record ContractSkuItem(
        string SkuId,
        string SkuPartNumber,
        string ProductName,

        // Units
        int PurchasedUnits,
        int AssignedUnits,
        int AvailableUnits,
        int SuspendedUnits,
        int WarningUnits,

        // Status
        string CapabilityStatus,   // "Enabled" | "Warning" | "Suspended"

        // Cost
        decimal UnitPriceMonthly,
        decimal MonthlySpend,       // UnitPrice × AssignedUnits
        decimal AnnualSpend,
        decimal WastedMonthlyCost,  // UnitPrice × AvailableUnits (purchased but unassigned)
        decimal WastedAnnualCost,
        string CurrencyCode,

        DateTimeOffset SyncedAt
    );

    public record ContractTotals(
        int TotalSkus,
        int TotalPurchased,
        int TotalAssigned,
        int TotalAvailable,
        int TotalSuspended,
        decimal UtilisationPercent,   // (Assigned / Purchased) × 100
        decimal TotalMonthlySpend,
        decimal TotalAnnualSpend,
        decimal WastedMonthlyCost,    // cost of all unassigned purchased licences
        decimal WastedAnnualCost
    );

    public record ContractAlerts(
        List<string> SuspendedSkus,    // SKUs with CapabilityStatus = "Suspended"
        List<string> WarningSkus,      // SKUs with WarningUnits > 0 or status = "Warning"
        List<string> OverAssignedSkus  // SKUs where AssignedUnits > PurchasedUnits
    );
}
