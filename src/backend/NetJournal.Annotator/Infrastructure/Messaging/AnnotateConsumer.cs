using MassTransit;
using NetJournal.Annotator.Application;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared;

namespace NetJournal.Annotator.Infrastructure.Messaging;

public class AnnotateConsumer(
    IDispatcher dispatcher,
    ILogger<AnnotateConsumer> logger)
    : IConsumer<ArticleCollected>
{
    public async Task Consume(ConsumeContext<ArticleCollected> context)
    {
        var articleId = context.Message.ArticleId;
        logger.LogInformation("Received ArticleCollected message for article {ArticleId}", articleId);

        await dispatcher.SendAsync(new AnnotateCommand(articleId), context.CancellationToken);
    }
}
