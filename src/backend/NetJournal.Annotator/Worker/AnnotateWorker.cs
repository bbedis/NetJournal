using NetJournal.Annotator.Infrastructure.Messaging;

namespace NetJournal.Annotator.Worker;

public class AnnotateWorker(AnnotateConsumer consumer, ILogger<AnnotateWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("Annotate worker started");
        await consumer.StartAsync(ct);
        logger.LogInformation("Annotate worker running");

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }

        logger.LogInformation("Annotate worker stopping");
    }
}
