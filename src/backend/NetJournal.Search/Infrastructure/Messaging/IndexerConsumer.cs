using MassTransit;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Search.Infrastructure.Messaging;

public class IndexerConsumer(
    ISearchRepository searchRepository,
    IArticleRepository articleRepository,
    ILogger<IndexerConsumer> logger)
    : IConsumer<AnnotatorDoneMessage>
{
    public async Task Consume(ConsumeContext<AnnotatorDoneMessage> context)
    {
        var doneMessage = context.Message;
        logger.LogInformation("Indexing article {ArticleId} to OpenSearch", doneMessage.ArticleId);

        var article = await articleRepository.GetByIdAsync(doneMessage.ArticleId, context.CancellationToken)
            ?? throw new InvalidOperationException($"Article {doneMessage.ArticleId} not found");

        await searchRepository.IndexAsync(article, context.CancellationToken);
        logger.LogInformation("Article {ArticleId} indexed successfully", doneMessage.ArticleId);
    }
}
