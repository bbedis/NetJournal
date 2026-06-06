using System.Text.Json;
using NetJournal.Annotator.Application;
using NetJournal.Shared;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Messaging;

namespace NetJournal.Annotator.Infrastructure.Messaging;

public class AnnotateConsumer(
    IDispatcher dispatcher,
    ILogger<AnnotateConsumer> logger,
    IMessageBus bus)
    : IHostedService, IAsyncDisposable
{
    private bool _disposed;

    public async Task StartAsync(CancellationToken ct)
    {
        await bus.SubscribeAsync<string>(
            Topology.AnnotatorQueue,
            Topology.Exchange,
            Topology.CollectorReady,
            async message =>
            {
                var articleId = JsonSerializer.Deserialize<Guid?>(message)
                    ?? throw new ArgumentException("Empty Guid");

                logger.LogInformation("Received annotate command for article {ArticleId}", articleId);
                await dispatcher.SendAsync(new AnnotateCommand(articleId), ct);
            },
            useRetryPattern: true);

        logger.LogInformation("Annotate consumer started on queue {Queue}", Topology.AnnotatorQueue);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        // No-op: the bus manages the consumer lifecycle
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await bus.DisposeAsync();
        _disposed = true;
    }
}
