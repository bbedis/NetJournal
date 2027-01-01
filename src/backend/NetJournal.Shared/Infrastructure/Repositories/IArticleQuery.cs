using System;
using System.Threading;
using System.Threading.Tasks;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Infrastructure.Repositories;

public interface IArticleQuery
{
    Task<Article?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// Returns articles in a given pipeline <paramref name="status"/> (e.g.
    /// "pending_annotation" == not yet annotated), newest first, capped at
    /// <paramref name="limit"/>. This is the abstraction that backs "fetch the not-annotated
    /// backlog" — the Annotator's own intake and the annotation test fixture export both use it,
    /// so no caller reaches into raw SQL / Dapper.
    /// </summary>
    /// <param name="olderThanUtc">
    /// Optional age gate: when non-null, only rows whose <c>collected_at</c> is strictly before
    /// this instant are returned. This is what lets the retry worker pick *stale* backlog (a
    /// pending article whose <c>ArticleCollected</c> message was lost) without re-draining rows
    /// the collector has only just written. Default null = no age filter.
    /// </param>
    Task<IEnumerable<Article>> GetByStatusAsync(string status, int limit, DateTime? olderThanUtc = null, CancellationToken ct = default);

    /// <summary>
    /// Headlines whose title — or any annotation tag — matches <paramref name="term"/>
    /// (case-insensitive substring), newest first, capped at <paramref name="limit"/>. Backs the
    /// Market service's news context for AI-written market articles: callers depend on this
    /// abstraction, never on raw SQL (rule I1). An empty or whitespace <paramref name="term"/>
    /// yields nothing. <paramref name="sinceUtc"/> narrows to articles published at or after it.
    /// </summary>
    Task<IEnumerable<Article>> SearchByTitleAsync(
        string term, int limit, CancellationToken ct = default, DateTime? sinceUtc = null);

    /// <summary>
    /// One round trip for the batch completion check: how many rows of <paramref name="batchId"/>
    /// are still in flight (<c>pending_annotation</c> or <c>annotated</c> — the work the
    /// Annotator and Indexer have not finished with) and how many the batch holds in total.
    /// Remaining 0 means the batch is fully treated; Total is the number the app shows —
    /// the batch's successes (annotated + indexed), failed and skipped excluded.
    /// </summary>
    Task<BatchCounts> CountBatchAsync(Guid batchId, CancellationToken ct = default);
}

/// <summary>Remaining (still pending/annotated) vs successes (annotated + indexed) of one batch.</summary>
public record BatchCounts(int Remaining, int Total);
