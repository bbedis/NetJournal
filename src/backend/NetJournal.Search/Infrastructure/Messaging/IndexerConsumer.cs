using System.Text.Json;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Messaging;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Search.Infrastructure.Messaging;

public class IndexerConsumer(
    ISearchRepository searchRepository,
    IArticleRepository articleRepository,
    ILogger<IndexerConsumer> logger,
    IMessageBus bus)
    : IHostedService, IAsyncDisposable
{
    private bool _disposed;

    public async Task StartAsync(CancellationToken ct)
    {
        await bus.SubscribeAsync<AnnotatorDoneMessage>(
            Topology.SearcherQueue,
            Topology.Exchange,
            Topology.AnnotatorDone,
            async message =>
            {
                var doneMessage = message ?? throw new ArgumentException("Empty message body");

                logger.LogInformation("Indexing article {ArticleId} to OpenSearch", doneMessage.ArticleId);

                var article = await articleRepository.GetByIdAsync(doneMessage.ArticleId, ct)
                    ?? throw new InvalidOperationException($"Article {doneMessage.ArticleId} not found");

                await searchRepository.IndexAsync(article, ct);
                logger.LogInformation("Article {ArticleId} indexed successfully", doneMessage.ArticleId);
            },
            useRetryPattern: true);

        logger.LogInformation("Indexer consumer started on queue {Queue}", Topology.SearcherQueue);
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
