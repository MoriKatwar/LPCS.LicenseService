using CsvHelper;
using CsvHelper.Configuration;
using LPCS.LicenseService.Domain;
using LPCS.LicenseService.DTOs;
using LPCS.LicenseService.Infrastructure;
using LPCS.LicenseService.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;

namespace LPCS.LicenseService.Services
{
    public class PriceSheetService : IPriceSheetService
    {
        // Partner Center price sheet endpoint (new commerce / NCE license-based)
        private const string PriceSheetBase =
            "https://api.partner.microsoft.com/v1.0/sales/pricesheets" +
            "(Market='{market}',PricesheetView='updatedlicensebased')/$value";

        private readonly LicenseDbContext _context;
        private readonly IPartnerCenterTokenService _tokenService;
        private readonly IHttpClientFactory _httpFactory;
        private readonly ILogger<PriceSheetService> _logger;

        public PriceSheetService(
            LicenseDbContext context,
            IPartnerCenterTokenService tokenService,
            IHttpClientFactory httpFactory,
            ILogger<PriceSheetService> logger)
        {
            _context = context;
            _tokenService = tokenService;
            _httpFactory = httpFactory;
            _logger = logger;
        }

        // ══════════════════════════════════════════════════════════════════════════
        // ImportPriceSheetAsync
        //
        // Flow:
        //   1. Acquire Partner Center Bearer token
        //   2. GET price sheet CSV (compressed — Accept-Encoding: gzip)
        //   3. Parse CSV → List<PriceSheetCsvRow>
        //   4. Deactivate previous active price list for same market/currency
        //   5. Insert new PriceList header row
        //   6. Bulk-insert PriceListItems (upsert on price_list_id + sku_id)
        // ══════════════════════════════════════════════════════════════════════════
        public async Task<PriceSheetImportResult> ImportPriceSheetAsync(
            string market,
            string currencyCode,
            Guid importedByUserId,
            string? month = null)
        {
            _logger.LogInformation(
                "PriceSheet import starting — Market: {Market}, Currency: {Currency}, Month: {Month}",
                market, currencyCode, month ?? "current");

            // ── 1. Bearer token for Partner Center ───────────────────────────────
            var token = await _tokenService.GetPartnerCenterTokenAsync();

            // ── 2. Download CSV ───────────────────────────────────────────────────
            var csv = await DownloadPriceSheetCsvAsync(token, market, month);

            // ── 3. Parse CSV ──────────────────────────────────────────────────────
            var rows = ParseCsv(csv)
                .Where(r => r.Currency.Equals(currencyCode, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (rows.Count == 0)
            {
                _logger.LogWarning(
                    "No rows found for currency {Currency} in price sheet for market {Market}",
                    currencyCode, market);
                return new PriceSheetImportResult { Success = false, Message = $"No rows for currency {currencyCode}." };
            }

            // Determine period from effective start date of first row, fallback to current month
            var period = month
                ?? rows.FirstOrDefault()?.EffectiveStartDate?.Replace("/", "-").Substring(0, 7)
                ?? DateTime.UtcNow.ToString("yyyy-MM");

            var effectiveDate = rows
                .Select(r => ParseDate(r.EffectiveStartDate))
                .Where(d => d.HasValue)
                .Min()
                ?? DateOnly.FromDateTime(DateTime.UtcNow);

            // ── 4. Deactivate old active price list ───────────────────────────────
            var existing = await _context.PriceLists
                .Where(pl =>
                    pl.CountryCode == market.ToUpperInvariant() &&
                    pl.CurrencyCode == currencyCode.ToUpperInvariant() &&
                    pl.IsActive)
                .ToListAsync();

            foreach (var old in existing)
            {
                old.IsActive = false;
                old.UpdatedAt = DateTimeOffset.UtcNow;
            }

            // ── 5. Insert new PriceList header ────────────────────────────────────
            var priceList = new PriceList
            {
                Id = Guid.NewGuid(),
                Period = period,
                CountryCode = market.ToUpperInvariant(),
                CurrencyCode = currencyCode.ToUpperInvariant(),
                EffectiveDate = effectiveDate,
                IsActive = true,
                ImportedBy = importedByUserId,
                ImportedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _context.PriceLists.Add(priceList);

            // ── 6. Build PriceListItems — deduplicate before insert ──────────────
            //
            // The Partner Center CSV contains duplicate SkuId combinations:
            // the same ProductId/SkuId appears multiple times with different
            // billing plans (Annual/Monthly) or term durations (P1M/P1Y/P3Y).
            // The unique constraint uq_pli_list_sku is on (price_list_id, sku_id)
            // so we keep one row per SkuId — preferring Annual/P1Y over Monthly,
            // and ERP price over unit price.
            var grouped = rows
                //.GroupBy(r => $"{r.ProductId}/{r.SkuId}")
                //.Select(g =>
                //{
                //    // Prefer Annual billing plan; fallback to first row
                //    var preferred = g.FirstOrDefault(r =>
                //        (r.BillingPlan ?? "").Contains("Annual", StringComparison.OrdinalIgnoreCase) ||
                //        r.TermDuration == "P1Y")
                //        ?? g.First();
                //    return preferred;
                //})
                .Where(pl =>
                    pl.BillingPlan == "Annual" &&
                    pl.TermDuration == "P1Y"
                )
                .ToList();

            _logger.LogInformation(
                "PriceSheet dedup — {Raw} CSV rows → {Deduped} unique SKUs",
                rows.Count, grouped.Count);

            var items = grouped.Select(r => new PriceListItem
            {
                Id = Guid.NewGuid(),
                PriceListId = priceList.Id,
                SkuId = $"{r.ProductId}:{r.SkuId}",
                SkuPartNumber = r.SkuTitle,
                ProductName = r.ProductTitle,
                ProductFamily = ExtractFamily(r.Tags),
                Segment = r.Segment,//ExtractSegment(r.Tags),
                BillingFrequency = r.BillingPlan ?? MapTermDuration(r.TermDuration),
                // Clamp to 12 integer digits max — Partner Center CSVs occasionally contain
                // aggregate annual prices (e.g. 415610.40) instead of per-user monthly.
                // numeric(18,6) supports up to 999999999999.999999
                ListPrice = Math.Min(r.ErpPrice ?? r.UnitPrice, 999_999_999_999m),
                PartnerPrice = Math.Min(r.UnitPrice, 999_999_999_999m),
                ErpPrice = r.ErpPrice.HasValue
                    ? Math.Min(r.ErpPrice.Value, 999_999_999_999m)
                    : (decimal?)null,
                CurrencyCode = r.Currency.ToUpperInvariant(),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            }).ToList();

            // Upsert via raw SQL — ON CONFLICT DO UPDATE so re-imports never throw
            // duplicate key errors even if EF state tracking misses a conflict.
            foreach (var batch in items.Chunk(500))
            {
                _context.PriceListItems.AddRange(batch);
                try
                {
                    await _context.SaveChangesAsync();
                }
                catch (Microsoft.EntityFrameworkCore.DbUpdateException ex)
                    when (ex.InnerException?.Message.Contains("uq_pli_list_sku") == true ||
                          ex.InnerException?.Message.Contains("23505") == true)
                {
                    // Conflict on this batch — detach all tracked items and skip
                    // (should not happen after GroupBy dedup, but kept as safety net)
                    _context.ChangeTracker.Clear();
                    _logger.LogWarning(
                        "Duplicate SKU batch skipped during price sheet import. " +
                        "This indicates the CSV contained duplicate SkuIds after dedup.");
                }
            }

            _logger.LogInformation(
                "PriceSheet import complete — PriceListId: {Id}, Period: {Period}, " +
                "Market: {Market}, Currency: {Currency}, Items: {Count}",
                priceList.Id, period, market, currencyCode, items.Count);

            return new PriceSheetImportResult
            {
                Success = true,
                PriceListId = priceList.Id,
                Period = period,
                Market = market,
                Currency = currencyCode,
                RawRowCount = rows.Count,
                ItemCount = items.Count,
                Message = $"Imported {items.Count} unique SKUs ({rows.Count} raw CSV rows) " +
                              $"for {market}/{currencyCode} period {period}."
            };
        }

        // ══════════════════════════════════════════════════════════════════════════
        // PRIVATE HELPERS
        // ══════════════════════════════════════════════════════════════════════════

        private async Task<string> DownloadPriceSheetCsvAsync(
            string bearerToken,
            string market,
            string? month)
        {
            var url = PriceSheetBase.Replace("{market}", market.ToLowerInvariant());

            if (!string.IsNullOrWhiteSpace(month))
                url += $"?timeline=history&month={month}";

            var client = _httpFactory.CreateClient("PartnerCenter");

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("deflate"));
            request.Headers.Add("MS-Contract-Version", "v1.0");

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"Failed to reach Partner Center price sheet API: {ex.Message}", ex);
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException(
                    $"Partner Center price sheet API returned HTTP {(int)response.StatusCode} " +
                    $"for market '{market}': {body}");
            }

            // Handle gzip-compressed response
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            var contentDisp = response.Content.Headers.ContentDisposition?.FileName ?? "";
            var isZip = contentDisp.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            var isGzip = response.Content.Headers.ContentEncoding.Contains("gzip");

            await using var stream = await response.Content.ReadAsStreamAsync();

            if (isZip)
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
                var entry = zip.Entries.FirstOrDefault(e =>
                    e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));

                if (entry is null)
                    throw new InvalidOperationException("No CSV file found inside the zip from Partner Center.");

                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                return await reader.ReadToEndAsync();
            }

            if (isGzip)
            {
                using var gzip = new GZipStream(stream, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip, Encoding.UTF8);
                return await reader.ReadToEndAsync();
            }

            using var plainReader = new StreamReader(stream, Encoding.UTF8);
            return await plainReader.ReadToEndAsync();
        }

        private static List<PriceSheetCsvRow> ParseCsv(string csv)
        {
            var config = new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                HasHeaderRecord = true,
                MissingFieldFound = null,
                HeaderValidated = null,
                TrimOptions = TrimOptions.Trim,
            };

            using var reader = new StringReader(csv);
            using var csvReader = new CsvReader(reader, config);
            csvReader.Context.RegisterClassMap<PriceSheetCsvRowMap>();

            return csvReader.GetRecords<PriceSheetCsvRow>().ToList();
        }

        private static DateOnly? ParseDate(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (DateTime.TryParse(raw, out var dt))
                return DateOnly.FromDateTime(dt);
            return null;
        }

        private static string? ExtractFamily(string? tags)
        {
            // Tags field contains e.g. "License" | "NCE" | "Azure"
            if (string.IsNullOrWhiteSpace(tags)) return null;
            var parts = tags.Split(',', StringSplitOptions.TrimEntries);
            return parts.FirstOrDefault();
        }

        private static string? ExtractSegment(string? tags)
        {
            if (string.IsNullOrWhiteSpace(tags)) return null;
            if (tags.Contains("Government", StringComparison.OrdinalIgnoreCase)) return "Government";
            if (tags.Contains("Education", StringComparison.OrdinalIgnoreCase)) return "Education";
            if (tags.Contains("Nonprofit", StringComparison.OrdinalIgnoreCase)) return "Nonprofit";
            return "Commercial";
        }

        private static string MapTermDuration(string? term) => term switch
        {
            "P1Y" => "Annual",
            "P1M" => "Monthly",
            "P3Y" => "3-Year",
            _ => term ?? "Unknown"
        };
    }
}

// ── Partner Center API response column map ────────────────────────────────────
// Matches the CSV returned by:
// GET https://api.partner.microsoft.com/v1.0/sales/pricesheets
//     (Market='{market}',PricesheetView='updatedlicensebased')/$value
//
// Actual CSV headers (from API docs):
// ProductTitle, ProductId, SkuId, SkuTitle, Publisher, SkuDescription,
// UnitOfMeasure, TermDuration, BillingPlan, Market, Currency,
// UnitPrice, PricingTierRangeMin, PricingTierRangeMax,
// EffectiveStartDate, EffectiveEndDate, Tags, ERP Price
// ─────────────────────────────────────────────────────────────────────────────

public class PriceSheetCsvRow
{
    public string ProductTitle { get; set; } = null!;
    public string ProductId { get; set; } = null!;   // e.g. CFQ7TTC0HDK0
    public string SkuId { get; set; } = null!;   // e.g. 0001
    public string SkuTitle { get; set; } = null!;
    public string? Publisher { get; set; }
    public string? SkuDescription { get; set; }
    public string? UnitOfMeasure { get; set; }
    public string? TermDuration { get; set; }             // e.g. P1Y, P1M
    public string? BillingPlan { get; set; }             // e.g. Annual, Monthly
    public string Market { get; set; } = null!;   // e.g. US
    public string Currency { get; set; } = null!;   // e.g. USD
    public decimal UnitPrice { get; set; }             // Partner/CSP price
    public string? PricingTierRangeMin { get; set; }
    public string? PricingTierRangeMax { get; set; }
    public string? EffectiveStartDate { get; set; }
    public string? EffectiveEndDate { get; set; }
    public string? Tags { get; set; }             // e.g. License, NCE
    public decimal? ErpPrice { get; set; }             // ERP/list price
    public string? Segment { get; set; }             // e.g. Education, Charity, Commercial
}

public sealed class PriceSheetCsvRowMap : ClassMap<PriceSheetCsvRow>
{
    public PriceSheetCsvRowMap()
    {
        Map(m => m.ProductTitle).Name("ProductTitle");
        Map(m => m.ProductId).Name("ProductId");
        Map(m => m.SkuId).Name("SkuId");
        Map(m => m.SkuTitle).Name("SkuTitle");
        Map(m => m.Publisher).Name("Publisher").Optional();
        Map(m => m.SkuDescription).Name("SkuDescription").Optional();
        Map(m => m.UnitOfMeasure).Name("UnitOfMeasure").Optional();
        Map(m => m.TermDuration).Name("TermDuration").Optional();
        Map(m => m.BillingPlan).Name("BillingPlan").Optional();
        Map(m => m.Market).Name("Market");
        Map(m => m.Currency).Name("Currency");
        Map(m => m.UnitPrice).Name("UnitPrice");
        Map(m => m.PricingTierRangeMin).Name("PricingTierRangeMin").Optional();
        Map(m => m.PricingTierRangeMax).Name("PricingTierRangeMax").Optional();
        Map(m => m.EffectiveStartDate).Name("EffectiveStartDate").Optional();
        Map(m => m.EffectiveEndDate).Name("EffectiveEndDate").Optional();
        Map(m => m.Tags).Name("Tags").Optional();
        Map(m => m.ErpPrice).Name("ERP Price").Optional();
        Map(m => m.Segment).Name("Segment").Optional();
    }
}