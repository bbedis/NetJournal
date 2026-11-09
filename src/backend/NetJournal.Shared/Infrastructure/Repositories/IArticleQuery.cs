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
    Task<IEnumerable<Article>> GetByStatusAsync(string status, int limit, CancellationToken ct = default);
}
