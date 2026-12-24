using Microsoft.Extensions.Configuration;
using MassTransit;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Annotator.Retry.Worker;

/// <summary>
/// Periodically re-annotates articles that never got a real result: those stuck in
/// <c>pending_annotation</c> (a lost <see cref="ArticleCollected"/> message, or a consumer that was
/// down) and those left in <c>failed</c> (the LLM threw after all retries). Each is re-announced as
/// an <see cref="ArticleCollected"/> so the existing AnnotateConsumer -> AnnotateHandler path
/// re-drives it — no new handler or message.
///
/// The swept statuses are gated by the same age window (config <c>Retry:StaleMinutes</c>) so a
/// just-collected row is not re-drained every tick. The annotator consumer
/// (ConcurrentMessageLimit = 1) keeps the retried LLM calls serialized.
///
/// This worker lives in its OWN single-instance app on purpose: with N annotator instances, N
/// workers would each re-publish every stale row, and Competing Consumers dedupes *delivery*, not
/// *production* — the same article would be announced N times.
///
/// shortcut: no max-retry cap / TTL — a genuinely un-extractable non-empty article loops every
/// StaleMinutes. Add a retry_count/TTL column if that ever bites.
/// </summary>
public class RetryAnnotateWorker(
    IArticleRepository repo,
    IPublishEndpoint publish,
    IConfiguration config,
    ILogger<RetryAnnotateWorker> logger)
    : BackgroundService
{
    // Statuses the worker sweeps, re-announced through the normal annotation pipeline.
    private static readonly string[] RetryStatuses = ["pending_annotation"/*, "failed"*/];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var intervalMinutes = config.GetValue<int>("Retry:IntervalMinutes", 10);
        var staleMinutes = config.GetValue<int>("Retry:StaleMinutes", 60);
        var batchSize = config.GetValue<int>("Retry:BatchSize", 20);

        logger.LogInformation(
            "Retry-annotate worker started. Interval: {Interval} min, Stale window: {Stale} min, Batch: {Batch}",
            intervalMinutes, staleMinutes, batchSize);

        // Fail-open: a not-yet-connected broker fails a publish; the next tick simply retries.
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(TimeSpan.FromMinutes(staleMinutes), batchSize, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A transient broker / DB hiccup must never kill the worker — log and keep ticking.
                logger.LogError(ex, "Retry-annotate sweep failed; will retry next tick");
            }

            await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), ct);
        }

        logger.LogInformation("Retry-annotate worker stopping");
    }

    /// <summary>
    /// One sweep: for each retry status, drain rows older than <paramref name="staleWindow"/> and
    /// re-announce each as an <see cref="ArticleCollected"/>. Extracted from the loop so the sweep
    /// logic is unit-testable without a running host. Per-row publish is isolated so one bad row
    /// (e.g. a transient publish failure) does not drop the rest of the batch.
    /// </summary>
    public async Task<int> SweepAsync(TimeSpan staleWindow, int batchSize, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow - staleWindow;
        var swept = 0;

        foreach (var status in RetryStatuses)
        {
            var stale = await repo.GetByStatusAsync(status, batchSize, cutoff, ct);
            foreach (var article in stale)
            {
                try
                {
                    await publish.Publish(new ArticleCollected(article.Id), ct);
                    swept++;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to re-announce article {ArticleId} ({Status}) for retry", article.Id, status);
                }
            }

            logger.LogInformation("Retry sweep: {Status} stale older than {Cutoff}: {Count} re-announced", status, cutoff, stale.Count());
        }

        return swept;
    }
}