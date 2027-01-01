using MassTransit;
using Microsoft.Extensions.Logging;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Notifications;
using NetJournal.Shared.Infrastructure.Repositories;
using Serilog;

namespace NetJournal.Annotator.Application;

public class AnnotateHandler(
    IArticleRepository repo,
    IArticleBodyFetcher bodyFetcher,
    ILlmClient llm,
    IPublishEndpoint publishEndpoint,
    ILogger<AnnotateHandler> logger)
    : ICommandHandler<AnnotateCommand, AnnotateResult>
{
    public async Task<AnnotateResult> HandleAsync(AnnotateCommand cmd, CancellationToken ct)
    {
        var article = await repo.GetByIdAsync(cmd.ArticleId, ct)
            ?? throw new NotFoundException($"Article {cmd.ArticleId} not found");

        // Feed summaries are truncated, and scraper list-page links carry no body at all. When the
        // stored content is missing or thin, fetch + clean the real article page so the LLM annotates
        // actual text. Gated on emptiness, so full-content RSS feeds pay no extra fetch.
        if (string.IsNullOrWhiteSpace(article.Content))
        {
            try
            {
                var body = await bodyFetcher.FetchAndCleanAsync(article.Url, ct);
                body = body?.Trim()?.ReplaceLineEndings();
                if (string.IsNullOrWhiteSpace(body))
                {
                    // Page fetched but no extractable text: a genuinely body-less link. Terminal —
                    // mark "skipped" so it is neither indexed as hollow metadata nor looped forever.
                    article = article with { Status = "skipped" };
                    await repo.UpdateAsync(article, ct);
                    // Terminal outcome: this may be the batch's last transition (the Indexer only
                    // sees rows that reach "annotated"), so the completion check runs here too.
                    await BatchCompletion.NotifyIfCompleteAsync(repo, publishEndpoint, logger, article.BatchId, ct);
                    return new AnnotateResult(article.Id, EntityMetadata.Empty);
                }
                // Carry the fetched body into the LLM step below. Record `with` threads it through the
                // local, so the final update persists it too — no refetch on a successful annotation.
                article = article with { Content = body };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Transient fetch failure (429/5xx/network/timeout): route to the retry path like a
                // failed LLM extraction — mark "failed" so the retry worker re-drives it, not a loss.
                Log.Warning("Body fetch failed for article {ArticleId}, marking 'failed' for retry: {Error}",
                    cmd.ArticleId, ex.Message);
                article = article with { Status = "failed" };
                await repo.UpdateAsync(article, ct);
                await BatchCompletion.NotifyIfCompleteAsync(repo, publishEndpoint, logger, article.BatchId, ct);
                return new AnnotateResult(article.Id, EntityMetadata.Empty);
            }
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
        else
            // The LLM failed after all retries: terminal like the paths above — run the check.
            await BatchCompletion.NotifyIfCompleteAsync(repo, publishEndpoint, logger, article.BatchId, ct);

        return new AnnotateResult(article.Id, metadata);
    }
}
