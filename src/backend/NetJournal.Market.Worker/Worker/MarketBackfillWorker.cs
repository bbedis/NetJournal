using NetJournal.Market.Application.Commands;
using NetJournal.Shared;

namespace NetJournal.Market.Worker;

/// <summary>
/// Backfill worker (run mode `backfill`): ONE pass, then stop the host — historical load is
/// not a cadence, there is nothing to loop on. Market:BackfillFrom (DateOnly, optional) is the
/// first date to ask for; unset defaults to five years back, the deepest window any free tier
/// in the registry serves in one call. Market:MaxParallelFetches travels in the command like
/// every other pipeline (decision #7).
/// </summary>
public class MarketBackfillWorker(
    IDispatcher dispatcher,
    IConfiguration config,
    IHostApplicationLifetime lifetime,
    ILogger<MarketBackfillWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var maxParallel = config.GetValue<int>("Market:MaxParallelFetches", 1);
        var from = config.GetValue<DateOnly?>("Market:BackfillFrom")
                   ?? DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-5);

        logger.LogInformation(
            "Market backfill worker started (from: {From}, MaxParallelFetches: {P})", from, maxParallel);

        try
        {
            var result = await dispatcher.SendAsync(
                new BackfillMarketCommand(from, maxParallel), ct);
            logger.LogInformation(
                "Market backfill complete: {Total} instruments, {Written} quotes",
                result.InstrumentsTotal, result.QuotesWritten);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown — not a failure.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Market backfill pass failed");
            Environment.ExitCode = 1;
        }

        // Without this the host outlives the pass and the CronJob pod never completes.
        lifetime.StopApplication();
    }
}