namespace LPCS.LicenseService.DTOs
{
    //public record UpdateLicenseRequest(
    //    string? ProductName = null,
    //    decimal? ErpCommercial = null,
    //    decimal? ErpCharity = null,
    //    int? SortOrder = null,
    //    bool? IsActive = null
    //);

    /// <summary>
    /// Update a license or suite. Only provided (non-null) fields are changed.
    /// Sending Includes replaces the entire mapping; use PATCH /includes for additive changes.
    /// </summary>
    public record UpdateLicenseRequest(
        string? ProductName = null,
        string? SkuType = null,
        string? Tier = null,
        string? UserType = null,
        int? MaxQty = null,
        decimal? ErpCommercial = null,
        decimal? ErpCharity = null,
        int? SortOrder = null,
        bool? IsActive = null,
        List<string>? Aliases = null,
        List<string>? Includes = null,
        RequiresRule? Requires = null
    );

}
