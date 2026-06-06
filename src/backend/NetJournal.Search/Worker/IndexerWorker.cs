using NetJournal.Search.Infrastructure.Messaging;

namespace NetJournal.Search.Worker;

public class IndexerWorker(IndexerConsumer consumer, ILogger<IndexerWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("Indexer worker started");
        await consumer.StartAsync(ct);
        logger.LogInformation("Indexer worker running");

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        logger.LogInformation("Indexer worker stopping");
    }
}
