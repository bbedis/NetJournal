using MassTransit;
using Microsoft.Extensions.Logging;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Shared.Infrastructure.Notifications;

/// <summary>
/// The one way a collector batch becomes a notification — the news-side twin of
/// <c>MarketChanges.NotifyAsync</c>. A batch is complete when no row of it is still in
/// <c>pending_annotation</c>/<c>annotated</c>; the last transition is observed either by the
/// Indexer (row → indexed) or by the Annotator (row → failed/skipped), so both call this and
/// whichever sees remaining = 0 publishes. Best-effort by design: it runs after the work it
/// describes has already succeeded, so a database or broker that is down costs the connected
/// apps their notification and nothing more — it must never fail the indexing or the
/// annotation that preceded it. A rare double-fire (both processes observe the last
/// transition) is tolerated: the message carries the BatchId and clients dedupe on it.
/// </summary>
public static class BatchCompletion
{
    public static async Task NotifyIfCompleteAsync(
        IArticleRepository repository,
        IPublishEndpoint publisher,
        ILogger logger,
        Guid? batchId,
        CancellationToken ct)
    {
        // Legacy rows carry no batch — there is nothing to complete and nothing to notify.
        if (batchId is null)
            return;

        BatchCounts counts;
        try
        {
            counts = await repository.CountBatchAsync(batchId.Value, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex,
                "Batch completion check failed for {BatchId} — the notification is skipped, the work stands",
                batchId.Value);
            return;
        }

        if (counts.Remaining > 0 || counts.Total == 0)
            return;

        try
        {
            await publisher.Publish(new ArticlesBatchIndexed(batchId.Value, counts.Total), ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Batch {BatchId} is complete but the notification could not be published — open apps stay stale until they reload",
                batchId.Value);
        }
    }
}