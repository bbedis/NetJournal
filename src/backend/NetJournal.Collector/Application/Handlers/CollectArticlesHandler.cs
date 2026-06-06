using System.Linq;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Messaging;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Collector.Application.Handlers;

public class CollectArticlesHandler(
    IEnumerable<ISourceReader> readers,
    IArticleRepository repo,
    IMessageBus bus)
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
            var articles = (await reader.FetchAsync(remaining, ct))
                .Take(remaining)
                .ToList();
            allArticles.AddRange(articles);
        }

        var newArticlesList = await repo.InsertUniqueAsync(allArticles, ct);
        var newArticles = newArticlesList as Article[] ?? newArticlesList.ToArray();
        var newCount = newArticles.Length;
        foreach (var article in newArticles)
        {
            await bus.PublishAsync(Topology.Exchange, Topology.CollectorReady, article.Id, ct);
        }

        return new CollectResult(allArticles.Count, newCount);
    }
}
