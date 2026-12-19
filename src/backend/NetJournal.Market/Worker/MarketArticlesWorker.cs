using NetJournal.Market.Application.Commands;
using NetJournal.Shared;

namespace NetJournal.Market.Worker;

/// <summary>
/// One-pass article worker (run mode `articles`, daily CronJob): dispatches a single
/// GenerateMarketArticlesCommand, logs the outcome, and stops the host so the process exits
/// with a code — the same K8s CronJob contract as <see cref="MarketCollectWorker"/>.
/// </summary>
public class MarketArticlesWorker(
    IDispatcher dispatcher,
    IHostApplicationLifetime lifetime,
    IConfiguration config,
    ILogger<MarketArticlesWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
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

        logger.LogInformation("Market articles worker started (target date: {Date})",
            targetDate?.ToString("yyyy-MM-dd") ?? "latest");

        try
        {
            var result = await dispatcher.SendAsync(new GenerateMarketArticlesCommand(targetDate), ct);
            logger.LogInformation(
                "Market articles complete: {Candidates} candidates, {Written} drafted, {Unverified} unverified",
                result.Candidates, result.ArticlesWritten, result.UnverifiedFigures);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown, not a failure — leave the exit code alone.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Market articles pass failed");
            Environment.ExitCode = 1;
        }
        finally
        {
            // Without this the host outlives the pass and the CronJob pod never completes.
            lifetime.StopApplication();
        }
    }
}