using LPCS.LicenseService.Interfaces;

namespace LPCS.LicenseService.Jobs
{
    // ══════════════════════════════════════════════════════════════════════════════
    // ScheduledPriceSheetJob
    //
    // Runs on the 1st of each month — mirrors the Partner Center update schedule.
    // Imports price sheets for all configured markets automatically.
    // Can also be triggered manually via POST /api/pricing/pricelist/import.
    //
    // Registered in Program.cs as a hosted service:
    //   builder.Services.AddHostedService<ScheduledPriceSheetJob>();
    // ══════════════════════════════════════════════════════════════════════════════

    public class ScheduledPriceSheetJob : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _config;
        private readonly ILogger<ScheduledPriceSheetJob> _logger;

        public ScheduledPriceSheetJob(
            IServiceScopeFactory scopeFactory,
            IConfiguration config,
            ILogger<ScheduledPriceSheetJob> logger)
        {
            _scopeFactory = scopeFactory;
            _config = config;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var runOnStartup = _config.GetValue<bool>("PriceSheetJob:RunOnStartup");

            if (runOnStartup)
            {
                _logger.LogInformation("PriceSheetJob: RunOnStartup = true — importing now.");
                await RunImportAsync(stoppingToken);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = TimeUntilFirstOfNextMonth();

                _logger.LogInformation(
                    "PriceSheetJob: next run in {Hours:F1} hours (1st of next month).",
                    delay.TotalHours);

                await Task.Delay(delay, stoppingToken);

                if (!stoppingToken.IsCancellationRequested)
                    await RunImportAsync(stoppingToken);
            }
        }

        private async Task RunImportAsync(CancellationToken ct)
        {
            var marketsRaw = _config["PriceSheetJob:Markets"] ?? "NL";
            var currenciesRaw = _config["PriceSheetJob:CurrencyCodes"] ?? "EUR";

            var markets = marketsRaw.Split(',', StringSplitOptions.TrimEntries);
            var currencies = currenciesRaw.Split(',', StringSplitOptions.TrimEntries);

            // Pair each market with its currency (parallel arrays)
            for (var i = 0; i < markets.Length && !ct.IsCancellationRequested; i++)
            {
                var market = markets[i];
                var currency = i < currencies.Length ? currencies[i] : currencies[0];

                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var svc = scope.ServiceProvider.GetRequiredService<IPriceSheetService>();

                    _logger.LogInformation(
                        "PriceSheetJob: importing {Market}/{Currency}...", market, currency);

                    var result = await svc.ImportPriceSheetAsync(
                        market, currency,
                        Guid.Empty,    // system import — no user context
                        month: null);  // current month

                    if (result.Success)
                        _logger.LogInformation(
                            "PriceSheetJob: {Market}/{Currency} — {Count} SKUs imported for {Period}.",
                            market, currency, result.ItemCount, result.Period);
                    else
                        _logger.LogWarning(
                            "PriceSheetJob: {Market}/{Currency} import failed — {Msg}",
                            market, currency, result.Message);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "PriceSheetJob: unhandled error importing {Market}/{Currency}",
                        market, currency);
                }
            }
        }

        // Calculate delay until midnight UTC on the 1st of next month
        private static TimeSpan TimeUntilFirstOfNextMonth()
        {
            var now = DateTime.UtcNow;
            var nextRun = new DateTime(now.Year, now.Month, 1, 0, 5, 0, DateTimeKind.Utc)
                              .AddMonths(1);
            return nextRun - now;
        }
    }
}
