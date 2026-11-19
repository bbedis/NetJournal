using MassTransit;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Collector.Application.Handlers;

public class CollectArticlesHandler(
    IEnumerable<ISourceReader> readers,
    IArticleRepository repo,
    IPublishEndpoint publishEndpoint,
    ILogger<CollectArticlesHandler> logger)
    : ICommandHandler<CollectArticlesCommand, CollectResult>
{
    public async Task<CollectResult> HandleAsync(CollectArticlesCommand command, CancellationToken ct)
    {
        // Bounded parallel fan-out: each source runs a COMPLETE isolated pipeline (fetch -> insert
        // its own batch -> publish its own new) so one source's 429/DB blip can neither abort nor
        // delay the cycle or the other sources. The parallelism degree is command.MaxParallelSources
        // (default 2). Aggregation is via Interlocked — the per-source batches never share a list, so
        // there is no cross-task clobbering; the source_cache is already upserted inside each
        // reader's FetchAsync, so nothing is written here but the articles.
        var readersArray = readers as ISourceReader[] ?? readers.ToArray();
        int retrieved = 0, fresh = 0;

        await Parallel.ForEachAsync(
            readersArray,
            new ParallelOptions { MaxDegreeOfParallelism = command.MaxParallelSources, CancellationToken = ct },
            async (reader, token) =>
            {
                try
                {
                    var articles = (await reader.FetchAsync(command.MaxArticles, token)).ToList();
                    Interlocked.Add(ref retrieved, articles.Count);
                    if (articles.Count == 0)
                        return;

                    var newArticles = (await repo.InsertUniqueAsync(articles, token)).ToList();
                    Interlocked.Add(ref fresh, newArticles.Count);
                    foreach (var article in newArticles)
                        await publishEndpoint.Publish(new ArticleCollected(article.Id), token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Per-source isolation: a single source failing must not abort or delay the
                    // cycle. Skip it and keep the others; cancellation is rethrown so shutdown
                    // is never swallowed.
                    logger.LogWarning(ex, "Source '{SourceType}' failed this cycle; isolated", reader.SourceType);
                }
            });

        return new CollectResult(Volatile.Read(ref retrieved), Volatile.Read(ref fresh));
    }
}
