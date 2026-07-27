namespace LPCS.LicenseService.Interfaces
{
    // ══════════════════════════════════════════════════════════════════════════════
    // LICENSE CATALOG SEEDER  — generated from license_component_map.csv
    // 59 SKUs — Business / Enterprise / Frontline / Components
    //
    // Idempotent: skips if already seeded unless force=true.
    // force=true: TRUNCATES license_component_map then re-inserts all rows.
    //
    // Usage:
    //   POST /api/pricing/catalog/seed          — seed if empty
    //   POST /api/pricing/catalog/seed?force=true — TRUNCATE + re-insert
    // ══════════════════════════════════════════════════════════════════════════════
    public interface ILicenseCatalogSeeder
    {
        Task<(bool AlreadySeeded, int SkuCount, string Message)> SeedCatalogAsync(bool force = false);
    }
    /// <summary>Result returned by SeedCatalogAsync — used by PricingController.</summary>
    public record CatalogSeedResult(
        bool AlreadySeeded,
        int SkuCount,
        string Message
    );
}
