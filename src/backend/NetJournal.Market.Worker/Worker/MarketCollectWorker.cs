using NetJournal.Market.Application.Commands;
using NetJournal.Shared;

namespace NetJournal.Market.Worker;

/// <summary>
/// Collection worker (run mode `collect`). Two cadences, one code path:
///   Market:PollingIntervalMinutes unset/0 → ONE pass, then stop the host so the process
///     exits with a code — the K8s CronJob contract (decision #2);
///   Market:PollingIntervalMinutes &gt; 0   → repeat on that interval, for the dev docker
///     compose where there is no CronJob (same shape as the Collector's
///     Collector:PollingIntervalMinutes, which the 10-minute E2E stack uses).
/// Concurrency cap travels in the command (decision #7): Market:MaxParallelFetches.
/// </summary>
public class MarketCollectWorker(
    IDispatcher dispatcher,
    IConfiguration config,
    IHostApplicationLifetime lifetime,
    ILogger<MarketCollectWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var maxParallel = config.GetValue<int>("Market:MaxParallelFetches", 1);
        var intervalMinutes = config.GetValue<int>("Market:PollingIntervalMinutes", 0);
        var eodPublishLagMinutes = config.GetValue<int>("Market:EodPublishLagMinutes", 15);
        var looping = intervalMinutes > 0;

        logger.LogInformation(
            "Market collect worker started (MaxParallelFetches: {P}, interval: {I}, EOD lag: {L} min)",
            maxParallel, looping ? $"{intervalMinutes} min" : "one pass", eodPublishLagMinutes);

        do
        {
            try
            {
                var result = await dispatcher.SendAsync(
                    new CollectMarketCommand(maxParallel, eodPublishLagMinutes), ct);
                logger.LogInformation(
                    "Market collect complete: {Total} instruments, {Written} quotes",
                    result.InstrumentsTotal, result.QuotesWritten);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Market collect pass failed");

                // A one-pass (CronJob) run must report failure through the exit code. The
                // looping dev cadence keeps going: one bad cycle is not a dead process.
                if (!looping)
                {
                    Environment.ExitCode = 1;
                    break;
                }
            }

            if (!looping)
                break;

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
        while (!ct.IsCancellationRequested);

        // Without this the host outlives the pass and the CronJob pod never completes.
        lifetime.StopApplication();
    }
}