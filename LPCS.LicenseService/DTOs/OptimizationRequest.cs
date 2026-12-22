namespace LPCS.LicenseService.DTOs
{
    /// <summary>Input to the solver for one user's optimization run.</summary>
    /// <summary>Input to the solver for one user's optimization run.</summary>
    public sealed class OptimizationRequest
    {
        /// <summary>"Commercial" | "Charity"</summary>
        public required string Segment { get; init; }

        /// <summary>"F" for frontline/kiosk; null for standard E-tier users.</summary>
        public string? UserType { get; init; }

        /// <summary>Leaf component SkuIds the user needs covered.</summary>
        public required IReadOnlyCollection<string> RequiredComponents { get; init; }

        /// <summary>
        /// Resolved price per SkuId (Annual, in the request currency), built by
        /// BuildPriceMapAsync's 5-level waterfall: TenantOverride → ResellerOverride
        /// → SuperAdminOverride → PriceListItems → ERP fallback.
        ///
        /// REQUIRED — the solver uses THIS for cost comparison, not
        /// CatalogEngine.GetPrice (which reads raw catalog ERP price only and
        /// has no knowledge of any pricing override). Previously the solver
        /// used CatalogEngine.GetPrice exclusively, meaning every pricing
        /// override in the system had zero effect on the actual optimization
        /// decision — PriceMap was built but only used to filter candidate
        /// eligibility, never to price them.
        /// </summary>
        public required IReadOnlyDictionary<string, decimal> PriceMap { get; init; }
    }
}
