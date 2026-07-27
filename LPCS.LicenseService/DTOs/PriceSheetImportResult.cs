namespace LPCS.LicenseService.DTOs
{
    public class PriceSheetImportResult
    {
        public bool Success { get; set; }
        public Guid? PriceListId { get; set; }
        public string? Period { get; set; }
        public string? Market { get; set; }
        public string? Currency { get; set; }
        public int RawRowCount { get; set; }   // total CSV rows before dedup
        public int ItemCount { get; set; }   // unique SKUs inserted
        public string Message { get; set; } = null!;
    }
}
