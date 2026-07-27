namespace LPCS.LicenseService.DTOs
{
    // ── Optimization Page DTOs (demo-ready) ──────────────────────────────────────

    /// <summary>
    /// Full optimization page response — summary section + table rows in one call.
    /// Drives the demo optimization screen directly.
    /// </summary>
    public record OptimizationPageResponse(
        OptimizationSummary Summary,
        List<OptimizationRow> Rows,
        int Total,
        int Page,
        int Limit,
        int Pages
    );

}
