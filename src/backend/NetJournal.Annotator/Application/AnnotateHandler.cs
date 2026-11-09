using MassTransit;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using Serilog;

namespace NetJournal.Annotator.Application;

public class AnnotateHandler(
    IArticleRepository repo,
    ILlmClient llm,
    IPublishEndpoint publishEndpoint)
    : ICommandHandler<AnnotateCommand, AnnotateResult>
{
    public async Task<AnnotateResult> HandleAsync(AnnotateCommand cmd, CancellationToken ct)
    {
        var article = await repo.GetByIdAsync(cmd.ArticleId, ct)
            ?? throw new NotFoundException($"Article {cmd.ArticleId} not found");

        EntityMetadata metadata;
        try
        {
            metadata = await llm.ExtractAsync(article.Content, ct);
        }
        catch (Exception ex)
        {
            // LLM endpoint unreachable / misconfigured / timed out: do NOT block
            // indexing. Log loudly and fall back to empty metadata so the article is
            // still marked annotated and indexed downstream (decouples enrichment from
            // pipeline liveness — e.g. when the external endpoint is down in E2E).
            // Structured via Serilog so it is visible + alertable (was Console.WriteLine).
            Log.Warning("LLM extraction failed for article {ArticleId}, falling back to empty metadata: {Error}", cmd.ArticleId, ex.Message);
            metadata = EntityMetadata.Empty;
        }

        article = article with { Status = "annotated", Metadata = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(metadata))! };
        await repo.UpdateAsync(article, ct);

        await publishEndpoint.Publish(
            new AnnotatorDoneMessage(article.Id, metadata), ct);

        return new AnnotateResult(article.Id, metadata);
    }
}
