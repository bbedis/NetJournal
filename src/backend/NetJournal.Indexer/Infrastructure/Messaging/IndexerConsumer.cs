using MassTransit;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Notifications;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Indexer.Infrastructure.Messaging;

public class IndexerConsumer(
    ISearchRepository searchRepository,
    IArticleRepository articleRepository,
    IPublishEndpoint publishEndpoint,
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

        // Record that the row reached OpenSearch. The annotator already committed "annotated"
        // BEFORE publishing this message, so re-writing "annotated" here recorded nothing: a row
        // whose index write was lost (index wiped, consumer down) was indistinguishable from one
        // that was indexed. "indexed" is the terminal state and the only proof the doc exists.
        await articleRepository.UpdateAsync(article with { Status = "indexed" }, context.CancellationToken);

        // The row just reached a terminal status: if this was the batch's last one, announce the
        // batch. Best-effort inside — a broker that is down costs the notification, not the index.
        await BatchCompletion.NotifyIfCompleteAsync(
            articleRepository, publishEndpoint, logger, article.BatchId, context.CancellationToken);

        logger.LogInformation("Article {ArticleId} indexed successfully", doneMessage.ArticleId);
    }
}
