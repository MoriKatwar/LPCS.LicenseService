namespace LPCS.LicenseService.DTOs
{
    public record UpsertOptimizationSettingsRequest(
        /// <summary>"platform" | "reseller" | "tenant"</summary>
        string Scope,
        Guid? ResellerId,
        Guid? TenantId,

        // All nullable — null = "inherit from parent level, don't override"
        decimal? ExchangeKioskMaxGb,
        decimal? ExchangePlan1MaxGb,
        int? ActiveThresholdDays,
        int? IdleThresholdDays,

        /// <summary>"Remove" | "Downgrade" | "Flag"</summary>
        string? InactiveUserAction,
        bool? AllowFrontlineDowngrade,

        /// <summary>Null = no floor. E.g. "BusinessBasic" = never recommend below BusinessBasic.</summary>
        string? MinimumTierFloor
    );
}
