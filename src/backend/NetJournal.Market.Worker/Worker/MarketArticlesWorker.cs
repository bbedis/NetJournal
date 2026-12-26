using NetJournal.Market.Application.Commands;
using NetJournal.Shared;

namespace NetJournal.Market.Worker;

/// <summary>
/// Article worker (run mode `articles`). Two cadences, one code path — the same shape as
/// <see cref="MarketCollectWorker"/>:
///   Market:Articles:PollingIntervalMinutes unset/0 → ONE pass, then stop the host so the
///     process exits with a code — the K8s CronJob contract;
///   Market:Articles:PollingIntervalMinutes &gt; 0   → repeat on that interval, so a quote that
///     lands after a pass (a provider publishing late) is still covered by the next one.
/// Each pass is idempotent: UNIQUE(topic_key, language) plus the existing-row check mean a
/// re-run only writes what is genuinely missing, never a duplicate.
/// </summary>
public class MarketArticlesWorker(
    IDispatcher dispatcher,
    IHostApplicationLifetime lifetime,
    IConfiguration config,
    ILogger<MarketArticlesWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var intervalMinutes = config.GetValue<int>("Market:Articles:PollingIntervalMinutes", 0);
        var looping = intervalMinutes > 0;

        // Optional backfill/spike hook: Market:Articles:TargetDate pins the pass to a
        // specific quote date instead of the latest one in the history (unset/empty = latest).
        var targetDateRaw = config["Market:Articles:TargetDate"];
        DateOnly? targetDate = null;
        if (!string.IsNullOrWhiteSpace(targetDateRaw))
        {
            if (DateOnly.TryParse(targetDateRaw, out var parsed))
                targetDate = parsed;
            else
                logger.LogWarning(
                    "Market:Articles:TargetDate '{Raw}' is not a valid date — falling back to the latest quote date",
                    targetDateRaw);
        }

        logger.LogInformation(
            "Market articles worker started (target date: {Date}, interval: {I})",
            targetDate?.ToString("yyyy-MM-dd") ?? "latest",
            looping ? $"{intervalMinutes} min" : "one pass");

        do
        {
            try
            {
                var result = await dispatcher.SendAsync(new GenerateMarketArticlesCommand(targetDate), ct);
                logger.LogInformation(
                    "Market articles complete: {Candidates} candidates, {Written} drafted, {Unverified} unverified",
                    result.Candidates, result.ArticlesWritten, result.UnverifiedFigures);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Market articles pass failed");

                // A one-pass (CronJob) run must report failure through the exit code. The
                // looping cadence keeps going: one bad cycle is not a dead process.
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