using NetJournal.Collector.Application.Commands;
using NetJournal.Shared;

namespace NetJournal.Collector.Worker;

public class CollectWorker(
    ICommandHandler<CollectArticlesCommand, CollectResult> handler,
    IConfiguration config,
    ILogger<CollectWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var interval = config.GetValue<int>("Collector:PollingIntervalHours", 6);
        var maxArticles = config.GetValue<int>("Collector:MaxArticlesPerCycle", 2000);

        logger.LogInformation("Collector worker started. Interval: {Interval}h, MaxArticles: {Max}", interval, maxArticles);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await handler.HandleAsync(new CollectArticlesCommand(maxArticles), ct);
                logger.LogInformation(
                    "Collection complete: {Retrieved} retrieved, {New} new articles",
                    result.Retrieved, result.New);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during article collection");
            }

            await Task.Delay(TimeSpan.FromHours(interval), ct);
        }

        logger.LogInformation("Collector worker stopping");
    }
}
