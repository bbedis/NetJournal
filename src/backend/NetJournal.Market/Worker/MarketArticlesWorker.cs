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
    ILogger<MarketArticlesWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("Market articles worker started");

        try
        {
            var result = await dispatcher.SendAsync(new GenerateMarketArticlesCommand(), ct);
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