using MassTransit;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Collector.Application.Handlers;

public class CollectArticlesHandler(
    ICollectorSourceRepository sources,
    IMarketProviderRepository providers,
    ISourceReaderFactory readerFactory,
    IArticleRepository repo,
    IPublishEndpoint publishEndpoint,
    ILogger<CollectArticlesHandler> logger)
    : ICommandHandler<CollectArticlesCommand, CollectResult>
{
    public async Task<CollectResult> HandleAsync(CollectArticlesCommand command, CancellationToken ct)
    {
        // The registry is read PER CYCLE, not cached at startup: a source disabled in the database
        // stops being fetched without a restart, and a newly seeded one starts being fetched.
        var rows = (await sources.GetEnabledAsync(ct)).ToList();
        var providerById = (await providers.GetAllAsync(ct)).ToDictionary(p => p.Id);

        // A source that cannot be built is skipped for THIS cycle, not fatal. With the registry in
        // the database a mis-seeded row or a missing API key would otherwise fail the whole cycle —
        // the throw used to happen while DI resolved, so a bad deployment failed at boot and was
        // visible there. This is the deliberate trade: the cycle survives, the log says why.
        var readers = new List<ISourceReader>(rows.Count);
        foreach (var row in rows)
        {
            try
            {
                _ = providerById.TryGetValue(row.ProviderId ?? Guid.Empty, out var provider);
                readers.Add(readerFactory.Create(new SourceConfig(
                    Type: row.Type,
                    Url: row.Url,
                    RateLimit: row.RateLimit,
                    Name: row.Name,
                    CssSelector: row.CssSelector,
                    ArticleXpath: row.ArticleXPath,
                    Provider: provider?.Name,
                    // The source's own cadence wins; otherwise the provider's. Null = unscheduled =
                    // polled on every cycle, which is what every RSS feed wants.
                    CadenceMinutes: row.CadenceMinutes ?? provider?.CadenceMinutes,
                    // The allowance is the provider's, not the source's: the quota belongs to the
                    // key, and several sources may spend the same one.
                    ProviderId: row.ProviderId,
                    RatePerDay: provider?.RatePerDay)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Source '{Url}' could not be built; skipped this cycle", row.Url);
            }
        }

        // Bounded parallel fan-out: each source runs a COMPLETE isolated pipeline (fetch -> insert
        // its own batch -> publish its own new) so one source's 429/DB blip can neither abort nor
        // delay the cycle or the other sources. The parallelism degree is command.MaxParallelSources
        // (default 2). Aggregation is via Interlocked — the per-source batches never share a list, so
        // there is no cross-task clobbering; the source_cache is already upserted inside each
        // reader's FetchAsync, so nothing is written here but the articles.
        int retrieved = 0, fresh = 0;

        // One batch per cycle: every row this cycle inserts carries it, and the completion check
        // (BatchCompletion) counts per batch — this is the unit the app's "N new articles" is.
        var batchId = Guid.NewGuid();

        await Parallel.ForEachAsync(
            readers,
            new ParallelOptions { MaxDegreeOfParallelism = command.MaxParallelSources, CancellationToken = ct },
            async (reader, token) =>
            {
                try
                {
                    var articles = (await reader.FetchAsync(command.MaxArticles, token)).ToList();
                    Interlocked.Add(ref retrieved, articles.Count);
                    if (articles.Count == 0)
                        return;

                    var newArticles = (await repo.InsertUniqueAsync(
                        articles.Select(a => a with { BatchId = batchId }), token)).ToList();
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