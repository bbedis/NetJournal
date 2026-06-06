using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Annotator.Infrastructure.Repositories;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Messaging;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Annotator.Application;

public class AnnotateHandler(
    IArticleRepository repo,
    IOllamaClient llm,
    IMessageBus bus)
    : ICommandHandler<AnnotateCommand, AnnotateResult>
{
    public async Task<AnnotateResult> HandleAsync(AnnotateCommand cmd, CancellationToken ct)
    {
        var article = await repo.GetByIdAsync(cmd.ArticleId, ct)
            ?? throw new NotFoundException($"Article {cmd.ArticleId} not found");

        var metadata = await llm.ExtractAsync(article.Content, ct);

        article = article with { Status = "annotated", Metadata = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(metadata, OllamaClient.AppJsonContext.Default.EntityMetadata))! };
        await repo.UpdateAsync(article, ct);

        await bus.PublishAsync(Topology.Exchange, Topology.AnnotatorDone,
            new AnnotatorDoneMessage(article.Id, metadata), cancellationToken: ct);

        return new AnnotateResult(article.Id, metadata);
    }
}
