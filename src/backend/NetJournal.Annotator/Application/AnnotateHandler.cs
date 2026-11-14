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

        // Body-less articles (e.g. scraper list-page links) have no text to extract from.
        // Mark them "skipped" so they are neither indexed as hollow "annotated" metadata nor
        // looped forever by the retry worker — a terminal, not a retryable miss.
        if (string.IsNullOrWhiteSpace(article.Content))
        {
            article = article with { Status = "skipped" };
            await repo.UpdateAsync(article, ct);
            return new AnnotateResult(article.Id, EntityMetadata.Empty);
        }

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
