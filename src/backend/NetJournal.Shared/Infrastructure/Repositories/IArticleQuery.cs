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
    /// Optional age gate: when non-null, only rows whose <c>updated_at</c> is strictly before this
    /// instant are returned. This is what lets the retry worker pick *stale* backlog (a pending
    /// article whose <c>ArticleCollected</c> message was lost, or a <c>failed</c> article worth a
    /// retry) without re-draining freshly-annotated rows every tick. Default null = no age filter.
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
}
