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
        var allArticles = new List<Article>();

        foreach (var reader in readers)
        {
            if (allArticles.Count >= command.MaxArticles)
                break;

            var remaining = command.MaxArticles - allArticles.Count;
            // Per-source isolation: one source failing (e.g. an upstream 429 "Too Many
            // Requests" from a rate-limited feed) must NOT abort the whole cycle. Skip it,
            // log a warning, and keep collecting from the remaining sources. Cancellation is
            // rethrown so shutdown is never swallowed.
            try
            {
                var articles = (await reader.FetchAsync(remaining, ct))
                    .Take(remaining)
                    .ToList();
                allArticles.AddRange(articles);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Source '{SourceType}' failed this cycle; skipping and continuing",
                    reader.SourceType);
            }
        }

        var newArticlesList = await repo.InsertUniqueAsync(allArticles, ct);
        var newArticles = newArticlesList.ToArray();
        var newCount = newArticles.Length;
        foreach (var article in newArticles)
        {
            await publishEndpoint.Publish(new ArticleCollected(article.Id), ct);
        }

        return new CollectResult(allArticles.Count, newCount);
    }
}
