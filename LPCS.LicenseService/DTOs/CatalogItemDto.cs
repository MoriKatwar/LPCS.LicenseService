namespace LPCS.LicenseService.DTOs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // PRODUCT MAPPING DTOs — FINAL
    //
    // KEY CONCEPT: the catalog uses a two-level model per component family:
    //
    //   Level 1 — Capability Atom (non-purchasable Component)
    //     SkuType    = "Component"
    //     purchasable = false
    //     includes   = []
    //     aliases    = []  ← aliases NOT used for price matching (non-purchasable)
    //     → Represents the logical capability. Bundles and Suites include this.
    //
    //   Level 2 — Purchasable Wrapper (purchasable Bundle/License/Component)
    //     SkuType    = "Bundle" | "License" | "Component"
    //     purchasable = true
    //     includes   = [capability atom SkuId]
    //     aliases    = [price-list product names / CFQ IDs / segment variants]
    //     userType   = null (E users) | "F" (Frontline-only)
    //     → Represents what you actually buy. The solver recommends this.
    //       aliases are used by BuildPriceMapAsync to find the price.
    //
    // Example — Intune Plan 2 family:
    //   Non-purchasable atom: "Intune_Plan2"
    //   Purchasable E-user:   "INTUNE_PLAN2_E" includes ["Intune_Plan2"]
    //                          aliases = ["Microsoft Intune Plan 2",
    //                                     "Microsoft Intune Plan 2 Government",
    //                                     "Microsoft Intune Plan 2 Education",
    //                                     "Microsoft Intune Plan 2 (Non-Profit Pricing)"]
    //   Purchasable F-user:   "INTUNE_PLAN2_FLW" includes ["Intune_Plan2"] UserType="F"
    //                          aliases = ["Microsoft Intune Plan 2 for FLW"]
    //
    // Example — Office 365 E3 family (2 bundles from same product family):
    //   Bundle 1: "O365_E3"      includes [ExOnline_Plan2, OneDrive_Plan2, Teams, ...]
    //                             aliases  = ["Office 365 E3", "Office 365 E3 (Non-Profit Pricing)"]
    //   Bundle 2: "O365_E3_EEA"  includes [ExOnline_Plan2, OneDrive_Plan2, ...]   ← no Teams
    //                             aliases  = ["Office 365 E3 EEA (no Teams)"]
    // ══════════════════════════════════════════════════════════════════════════════

    public record CatalogItemDto(
        Guid Id,
        string SkuId,
        string ProductName,
        /// <summary>
        /// "Component" = atomic capability unit (typically non-purchasable).
        /// "Bundle"    = purchasable grouping of Components (e.g. Office 365 E3).
        /// "Suite"     = purchasable top-level package containing Bundles + Components (e.g. M365 E3).
        /// "Business"  = purchasable Business-tier SKU (max 300 seats).
        /// "License"   = generic purchasable single-service standalone SKU.
        /// </summary>
        string SkuType,
        string Tier,
        /// <summary>null = Enterprise + Frontline. "F" = Frontline-only.</summary>
        string? UserType,
        int MaxQty,
        /// <summary>
        /// true  = this entry appears as a solver candidate and has a price from price_list_items.
        ///         aliases_json IS used by BuildPriceMapAsync.
        /// false = capability atom included in Bundles/Suites; never recommended standalone.
        ///         aliases_json is only used by ResolveCurrentSkus (assignment matching).
        /// </summary>
        bool Purchasable,
        /// <summary>
        /// Price-list product names, Partner Center IDs, CFQ codes, and segment
        /// variants that all map to this catalog entry.
        ///
        /// CRITICAL: These are only used for price matching (BuildPriceMapAsync)
        /// when purchasable = true. Put all product name variants here:
        ///   "Microsoft Intune Plan 2"
        ///   "Microsoft Intune Plan 2 Government"
        ///   "Microsoft Intune Plan 2 Education"
        ///   "cfq7ttc0lh9z/000j"
        /// </summary>
        List<string> Aliases,
        /// <summary>
        /// Direct child SkuIds (one level only).
        /// For a Bundle: list of Component SkuIds it covers.
        /// For a Suite:  list of Bundle and/or Component SkuIds it covers.
        /// For a Component (purchasable wrapper): the non-purchasable capability atom.
        /// For a Component (non-purchasable atom): empty.
        /// </summary>
        List<string> Includes,
        /// <summary>
        /// Prerequisite rule: { anyOf: [[skuId, ...], ...] } — the entry is only
        /// a valid recommendation if at least one inner group's SkuIds are ALL
        /// present in the user's current or recommended licenses. Null = no gating.
        /// This is an OBJECT, not a string array — never parse it with ParseJsonArray.
        /// </summary>
        RequiresRule? Requires,
        decimal ErpCommercial,
        decimal? ErpCharity,
        bool IsActive,
        int SortOrder,
        Guid? CreatedBy,
        Guid? UpdatedBy,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt
    );

    public record LicenseDetailDto(
        CatalogItemDto Item,
        List<string> DirectIncludes,
        List<string> TransitiveIncludes
    );

    public record CatalogPageResponse(
        int Total,
        int Page,
        int Limit,
        List<CatalogItemDto> Items
    );

    // ── Component requests ────────────────────────────────────────────────────────

    /// <summary>
    /// Create a catalog Component entry.
    ///
    /// TWO USAGE PATTERNS:
    ///
    /// Pattern A — Non-purchasable capability atom (purchasable = false, default):
    ///   The logical capability that Bundles/Suites include.
    ///   e.g. SkuId = "Intune_Plan2", purchasable = false, aliases = []
    ///   Used as a reference node in the include tree. Never recommended standalone.
    ///   aliases_json is only used for ResolveCurrentSkus (matching user assignments).
    ///
    /// Pattern B — Purchasable wrapper component (purchasable = true):
    ///   A standalone product the solver CAN recommend.
    ///   e.g. SkuId = "INTUNE_PLAN2_E", purchasable = true
    ///        aliases = ["Microsoft Intune Plan 2", "Microsoft Intune Plan 2 Government", ...]
    ///        includes = ["Intune_Plan2"]   ← the capability atom
    ///        userType = null (E users) | "F" (Frontline only)
    ///   aliases_json IS used by BuildPriceMapAsync to find the price from price_list_items.
    ///
    /// For the Frontline variant, create a SEPARATE entry with userType = "F":
    ///   SkuId = "INTUNE_PLAN2_FLW", purchasable = true, userType = "F"
    ///   aliases = ["Microsoft Intune Plan 2 for FLW"]
    ///   includes = ["Intune_Plan2"]
    /// </summary>
    public record CreateComponentRequest(
        /// <summary>Internal catalog identifier. Unique, max 100 chars, no spaces.</summary>
        string SkuId,

        string ProductName,

        /// <summary>Component | Bundle | Business | Suite</summary>
        string SkuType,

        /// <summary>None | Frontline | F1 | F3 | BusinessBasic | BusinessStandard | BusinessPremium | E1 | E3 | E5 | Component</summary>
        string Tier,

        /// <summary>null = all users. "F" = Frontline-only.</summary>
        string? UserType = null,

        /// <summary>aliases_json — Partner Center IDs, CFQ codes, price-list product name variants.</summary>
        List<string>? Aliases = null,

        /// <summary>includes_json — direct child SkuIds (one level).</summary>
        List<string>? Includes = null,

        /// <summary>requires_json — prerequisite rules: { anyOf: [[skuId, ...], ...] }</summary>
        RequiresRule? Requires = null,

        /// <summary>erp_commercial — Annual EUR/user. Fallback when no price_list match.</summary>
        decimal? ErpCommercial = null,

        /// <summary>erp_charity — Nonprofit/charity price. Null if no variant.</summary>
        decimal? ErpCharity = null
    );

    /// <summary>Update component. Only supplied (non-null) fields are changed.</summary>
    public record UpdateComponentRequest(
        string? ProductName = null,
        /// <summary>Component | Bundle | Business | Suite.</summary>
        string? SkuType = null,
        string? Tier = null,
        /// <summary>Pass "" to clear Frontline restriction.</summary>
        string? UserType = null,
        /// <summary>0 = unlimited.</summary>
        int? MaxQty = null,
        decimal? ErpCommercial = null,
        decimal? ErpCharity = null,
        int? SortOrder = null,
        bool? IsActive = null,
        List<string>? Aliases = null,
        List<string>? Includes = null,
        RequiresRule? Requires = null
    );

    // ── License / Bundle / Suite requests ─────────────────────────────────────────

    /// <summary>
    /// Create a Bundle, Suite, or generic License entry.
    ///
    /// Bundle rules:
    ///   - SkuType must be "Bundle"
    ///   - includes may only contain SkuIds with SkuType = "Component"
    ///   - includes represents the components this Bundle covers
    ///   - aliases maps to price-list product names (can map multiple variants to one Bundle)
    ///   - A SEPARATE Bundle must be created for the EEA/no-Teams variant
    ///
    /// Suite rules:
    ///   - SkuType must be "Suite"
    ///   - includes may contain SkuIds with SkuType = "Bundle" or "Component"
    ///   - aliases maps to price-list product names for this Suite
    /// </summary>
    public record CreateLicenseRequest(
        string SkuId,
        string ProductName,
        /// <summary>Bundle | Suite | License | Business | Component</summary>
        string SkuType,
        /// <summary>F1 | F3 | E1 | E3 | E5 | BusinessBasic | BusinessStandard | BusinessPremium | Component | None</summary>
        string Tier,
        /// <summary>null = standard; "F" = Frontline-only.</summary>
        string? UserType = null,
        int? MaxQty = null,
        /// <summary>
        /// For Bundles: Component SkuIds this bundle covers.
        /// For Suites:  Bundle and/or Component SkuIds this suite covers.
        /// </summary>
        List<string>? Includes = null,
        /// <summary>
        /// Price-list product names and Partner Center IDs.
        /// Include ALL segment variants (commercial, non-profit, government, education).
        /// BuildPriceMapAsync uses these to find the correct price from price_list_items.
        /// </summary>
        List<string>? Aliases = null,
        RequiresRule? Requires = null,
        decimal? ErpCommercial = null,
        decimal? ErpCharity = null,
        int? SortOrder = null
    );

    

    public record ModifyIncludesRequest(List<string> SkuIds);

    public record RequiresRule(List<List<string>> AnyOf);

    // ── Catalog utilities ─────────────────────────────────────────────────────────

    public record ResolveTreeDto(
        string SkuId,
        string ProductName,
        string SkuType,
        List<SkuRef> DirectIncludes,
        List<SkuRef> TransitiveIncludes
    );

    public record SkuRef(string SkuId, string ProductName, string SkuType);

    public record ValidateIncludesRequest(string SkuId, List<string> Includes);

    public record ValidateIncludesResponse(
        bool IsValid,
        List<string> Missing,
        bool HasCycle,
        List<string> CyclePath
    );

    public record ValidateEngineResponse(
        bool IsValid,
        int TotalComponents,
        int MatchedComponents,
        int UnrecognisedCount,
        List<EngineIdIssue> Issues
    );

    public record EngineIdIssue(
        string Severity,
        string CatalogSkuId,
        string CatalogProductName,
        string Detail
    );
}
