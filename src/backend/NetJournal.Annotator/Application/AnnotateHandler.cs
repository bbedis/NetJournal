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
        bool failed;
        try
        {
            metadata = await llm.ExtractAsync(article.Content, ct);
            failed = false;
        }
        catch (Exception ex)
        {
            // LLM extraction failed after all retries (endpoint down / misconfigured / timed
            // out / truncated output). Mark the article `failed` — NOT `annotated` — so the
            // retry worker re-annotates it later instead of indexing hollow metadata. Structured
            // via Serilog so it is visible + alertable (was Console.WriteLine).
            Log.Warning("LLM extraction failed for article {ArticleId}, marking 'failed' for retry: {Error}", cmd.ArticleId, ex.Message);
            metadata = EntityMetadata.Empty;
            failed = true;
        }

        // A failed extraction is left unindexed: publish downstream only on success, so a `failed`
        // article never pollutes the search index until a retry succeeds.
        var status = failed ? "failed" : "annotated";
        article = article with { Status = status, Metadata = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(metadata))! };
        await repo.UpdateAsync(article, ct);

        if (!failed)
            await publishEndpoint.Publish(
                new AnnotatorDoneMessage(article.Id, metadata), ct);

        return new AnnotateResult(article.Id, metadata);
    }
}
