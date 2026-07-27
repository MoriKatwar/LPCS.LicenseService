namespace LPCS.LicenseService.DTOs
{
    public record PagedResponse<T>(int Total, int Page, int Limit, int Pages, List<T> Items);
}
