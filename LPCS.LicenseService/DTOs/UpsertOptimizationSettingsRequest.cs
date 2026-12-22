using LPCS.LicenseService.Domain;

namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // UPSERT OPTIMIZATION SETTINGS REQUEST
    //
    // Used by PUT /api/optimization/settings/platform|reseller|tenant
    //
    // GAP 1 FIX: DefenderEndpoint/DefenderOffice365/EntraId/Intune
    //   OLD valid values: "None" | "Plan1" | "Plan2"
    //   NEW valid values: "Auto" | "Ignore" | "Plan1" | "Plan2"
    //
    // GAP 2 FIX: WindowsEnterprise + SharePointUsage
    //   OLD type: bool?
    //   NEW type: string? with values "Auto" | "Ignore" | "Required"
    //
    // GAP 3 FIX: IsCharity + IsEducation added
    // ══════════════════════════════════════════════════════════════════════════════
    // ── Upsert request ────────────────────────────────────────────────────────────

    /// <summary>
    /// Upsert settings at a specific scope level.
    ///
    /// Scope   | Required keys        | Who can write
    /// --------|----------------------|-------------------------------
    /// superadmin | (none)            | SuperAdmin only
    /// reseller   | ResellerId        | SuperAdmin + Reseller
    /// tenant     | TenantId          | SuperAdmin + Reseller
    /// user       | TenantId + UserId | SuperAdmin + Reseller
    ///
    /// Only supply the fields you want to set. Omitted (null) fields
    /// inherit from the parent scope — they are NOT cleared.
    /// To explicitly clear a field back to "inherit", set it to the
    /// sentinel value defined per-type (e.g. -1 for decimals, "" for strings).
    /// </summary>
    public class UpsertOptimizationSettingsRequest
    {
        /// <summary>superadmin | reseller | tenant | user</summary>
        public string Scope { get; set; } = "tenant";

        // ── Scope keys ────────────────────────────────────────────────────────────
        public Guid? ResellerId { get; set; }
        public Guid? TenantId { get; set; }
        /// <summary>Required when Scope = "user".</summary>
        public Guid? UserId { get; set; }

        // ── Settings fields (null = leave unchanged / inherit) ────────────────────
        public decimal? ExchangeKioskMaxGb { get; set; }
        public decimal? ExchangePlan1MaxGb { get; set; }
        public decimal? OneDriveKioskMaxGb { get; set; }
        public decimal? OneDrivePlan1MaxGb { get; set; }
        public int? ActiveThresholdDays { get; set; }
        public int? IdleThresholdDays { get; set; }
        public int? LongIdleThresholdDays { get; set; }
        public string? InactiveUserAction { get; set; }
        public bool? AllowFrontlineDowngrade { get; set; }
        public string? MinimumTierFloor { get; set; }
        public string? TenantType { get; set; }
        public bool? IsCharity { get; set; }
        public bool? IsEducation { get; set; }
        public string? DefenderEndpoint { get; set; }
        public string? DefenderOffice365 { get; set; }
        public string? EntraId { get; set; }
        public string? Intune { get; set; }
        public string? WindowsEnterprise { get; set; }
        public string? SharePointUsage { get; set; }
        public bool? InformationProtection { get; set; }
        public bool? InsiderRiskManagement { get; set; }
        public bool? EDiscoveryAudit { get; set; }
        public bool? LocalOfficeUsage { get; set; }
    }
    // ── Read response ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Settings effective for a specific scope row (raw — not resolved).
    /// Null fields = "inherit from parent scope".
    /// </summary>
    public class OptimizationSettingsDto
    {
        public Guid Id { get; set; }
        public string Scope { get; set; } = "";
        public Guid? ResellerId { get; set; }
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public bool IsActive { get; set; }
        public Guid? CreatedBy { get; set; }
        public Guid? UpdatedBy { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }

        // All nullable — null = "inherited from parent"
        public decimal? ExchangeKioskMaxGb { get; set; }
        public decimal? ExchangePlan1MaxGb { get; set; }
        public decimal? OneDriveKioskMaxGb { get; set; }
        public decimal? OneDrivePlan1MaxGb { get; set; }
        public int? ActiveThresholdDays { get; set; }
        public int? IdleThresholdDays { get; set; }
        public int? LongIdleThresholdDays { get; set; }
        public string? InactiveUserAction { get; set; }
        public bool? AllowFrontlineDowngrade { get; set; }
        public string? MinimumTierFloor { get; set; }
        public string? TenantType { get; set; }
        public bool? IsCharity { get; set; }
        public bool? IsEducation { get; set; }
        public string? DefenderEndpoint { get; set; }
        public string? DefenderOffice365 { get; set; }
        public string? EntraId { get; set; }
        public string? Intune { get; set; }
        public string? WindowsEnterprise { get; set; }
        public string? SharePointUsage { get; set; }
        public bool? InformationProtection { get; set; }
        public bool? InsiderRiskManagement { get; set; }
        public bool? EDiscoveryAudit { get; set; }
        public bool? LocalOfficeUsage { get; set; }
    }

    /// <summary>
    /// Fully resolved settings — all fields non-null after waterfall.
    /// Includes metadata showing which scope each field was resolved from.
    /// </summary>
    public class ResolvedSettingsResponse
    {
        /// <summary>The fully resolved settings object (all fields filled).</summary>
        public ResolvedOptimizationSettings Resolved { get; set; } = new();

        /// <summary>
        /// Per-field source map: fieldName → scope that provided the value.
        /// e.g. { "DefenderEndpoint": "reseller", "ExchangeKioskMaxGb": "system" }
        /// Useful for UI to show which level each setting comes from.
        /// </summary>
        public Dictionary<string, string> FieldSources { get; set; } = new();

        /// <summary>Highest-priority scope that had ANY value set.</summary>
        public string EffectiveScope { get; set; } = "system";
    }
}
