namespace LPCS.LicenseService.DTOs
{
    public record PagedSuperAdminResponse<T>(
        int Total,
        int Page,
        int Limit,
        int Pages,
        List<T> Items,
        string? Note = null
    );
}
