using MassTransit;
using Microsoft.Extensions.Configuration;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Notifications;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.IndexReconciler.Worker;

/// <summary>
/// Closes the gap between what Postgres believes and what OpenSearch holds. The Indexer marks a
/// row <c>indexed</c> only after the write succeeds, but nothing ever checks the reverse: an index
/// that lost documents (volume wiped, shard lost, a partial reindex) leaves rows claiming
/// <c>indexed</c> while the search API cannot return them. This worker finds those rows and
/// writes them back — from the metadata already on the row, so no LLM is involved.
///
/// Two cadences, one code path (same contract as <c>Market:PollingIntervalMinutes</c>):
///   Reconcile:IntervalMinutes unset/0 → ONE pass, then stop the host so the process exits with a
///     code — the K8s CronJob contract. This is the DEFAULT: a CronJob that forgets the env must
///     not loop forever, so one-pass is what an unset value gives.
///   Reconcile:IntervalMinutes &gt; 0   → repeat on that interval, for the dev compose where there
///     is no CronJob (compose sets it explicitly to 30, so it keeps looping).
///
/// Repairing in place rather than requeueing to <c>pending_annotation</c> is deliberate: a
/// requeue re-runs the LLM per article and re-derives metadata that may differ from what was
/// already curated. The row already carries the extracted facets, so the repair costs one index
/// write and changes nothing about the article's meaning.
///
/// It also re-fires the batch completion check. A batch stalls when a row never reaches the
/// Indexer — the annotator died after committing <c>annotated</c> but before publishing — so
/// <c>remaining</c> stays above zero forever and the browser is never told. Repairing the row here
/// is the last thing that can drive it to zero, so the check runs after every repaired row.
///
/// <remarks>
/// <see cref="IPublishEndpoint"/> is deliberately NOT injected: MassTransit registers it SCOPED
/// while a BackgroundService is a singleton IHostedService, and DI validation rejects that
/// combination outright — the host fails to build. It is resolved from a scope per pass instead,
/// the shape <c>RetryAnnotateWorker</c> uses.
/// </remarks>
///
/// shortcut: the sweep is capped at Reconcile:BatchSize per status with no pagination, so a
///   corpus larger than the cap is only partially reconciled per pass. Raise the cap, or page,
///   if the backlog ever exceeds it.
/// </summary>
public class ReconcileWorker(
    IArticleRepository repo,
    ISearchRepository search,
    IServiceScopeFactory scopes,
    IConfiguration config,
    IHostApplicationLifetime lifetime,
    ILogger<ReconcileWorker> logger)
    : BackgroundService
{
    // Statuses that claim the document is in the index. "skipped" is deliberately absent: a
    // body-less link was never indexed and must not be re-driven.
    private static readonly string[] ProcessedStatuses = ["annotated", "indexed"];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var intervalMinutes = config.GetValue<int>("Reconcile:IntervalMinutes", 0);
        var batchSize = config.GetValue<int>("Reconcile:BatchSize", 500);
        var looping = intervalMinutes > 0;

        logger.LogInformation(
            "Index reconciler started. Interval: {Interval}, Batch: {Batch}",
            looping ? $"{intervalMinutes} min" : "one pass", batchSize);

        do
        {
            try
            {
                await ReconcileAsync(batchSize, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A looping worker survives a hiccup; a one-pass (CronJob) run has no next tick,
                // so it reports through the exit code instead of exiting 0 on a failed pass.
                logger.LogError(ex, "Index reconcile pass failed");
                if (!looping)
                {
                    Environment.ExitCode = 1;
                    break;
                }
            }

            if (!looping)
                break;

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
        while (!ct.IsCancellationRequested);

        logger.LogInformation("Index reconciler stopping");
        lifetime.StopApplication();
    }

    /// <summary>
    /// One pass: for each processed status, re-index the rows OpenSearch does not hold. Extracted
    /// from the loop so it is unit-testable without a host, a cluster or a database.
    /// </summary>
    /// <returns>How many rows were re-indexed.</returns>
    public async Task<int> ReconcileAsync(int batchSize, CancellationToken ct = default)
    {
        // Fail-safe before anything is touched. An unreachable cluster makes every per-row lookup
        // fail, and "the lookup failed" is NOT "the document is missing" — treating it as missing
        // would rewrite the whole corpus on a hiccup. An outage must cost a skipped pass.
        bool indexExists;
        try
        {
            indexExists = await search.IndexExistsAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex,
                "OpenSearch unreachable — skipping this pass and re-indexing NOTHING. " +
                "A down cluster is not proof that documents are missing.");
            return 0;
        }

        var repaired = 0;
        var skipped = 0;
        // One scope for the whole pass: a repair can run up to BatchSize rows and each needs the
        // publisher for the completion check. Disposed on every exit path below.
        using var scope = scopes.CreateScope();
        foreach (var status in ProcessedStatuses)
        {
            var rows = await repo.GetByStatusAsync(status, batchSize, ct: ct);
            foreach (var article in rows)
            {
                // Index missing entirely: every row is by definition absent, so repair all of
                // them. Distinct from the unreachable case above, which returned already.
                if (indexExists)
                {
                    Article? inIndex;
                    try
                    {
                        inIndex = await search.GetByIdAsync(article.Id.ToString(), ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // The cluster answered the index probe but a per-row read failed. Stop
                        // rather than guess: a partial repair is worse than a skipped pass.
                        logger.LogError(ex,
                            "Read failed for article {ArticleId} mid-pass — stopping, {Done} repaired so far",
                            article.Id, repaired);
                        return repaired;
                    }

                    if (inIndex is not null)
                        continue;
                }

                // Write the document back from the row's own metadata, with the same two calls the
                // Indexer makes — so the document carries whatever the row carried, exactly as a
                // normal pass would produce. Index FIRST: if the write fails the row keeps its old
                // status and the next pass retries it, rather than recording "indexed" for a
                // document that is not there (the bug the Indexer's own status fix closed).
                //
                // A row OpenSearch refuses is logged and skipped, NOT fatal: one document the
                // cluster will not accept must not halt the sweep for every other row. The row
                // keeps its status, so the next pass tries it again.
                try
                {
                    await search.IndexAsync(article, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    skipped++;
                    logger.LogError(ex,
                        "Article {ArticleId} could not be re-indexed — left as '{Status}', pass continues",
                        article.Id, status);
                    continue;
                }

                await repo.UpdateAsync(article with { Status = "indexed" }, ct);
                repaired++;

                // The row just reached a terminal status. Best-effort inside — a broker that is
                // down costs the notification, never the repair that already succeeded.
                await BatchCompletion.NotifyIfCompleteAsync(
                    repo, scope.ServiceProvider.GetRequiredService<IPublishEndpoint>(),
                    logger, article.BatchId, ct);

                logger.LogWarning(
                    "Article {ArticleId} is '{Status}' in Postgres but absent from OpenSearch — re-indexed from its stored metadata",
                    article.Id, status);
            }

            logger.LogInformation(
                "Reconcile pass: {Status} checked, {Repaired} re-indexed, {Skipped} refused by the cluster (index present: {Exists})",
                status, repaired, skipped, indexExists);
        }

        return repaired;
    }
}