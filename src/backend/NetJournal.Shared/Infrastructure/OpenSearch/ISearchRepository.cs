using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Application;

namespace NetJournal.Shared.Infrastructure.OpenSearch;

public interface ISearchRepository
{
    Task IndexAsync(Article article, CancellationToken ct = default);
    Task<Article?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<SearchResult> SearchAsync(ArticleSearchQuery query, CancellationToken ct = default);

    /// <summary>
    /// True when the article index exists and the cluster answered. Throws when the cluster is
    /// unreachable, which is the point: a caller can tell "the index is gone, every row is
    /// missing" from "OpenSearch is down, we know nothing" — and only the first justifies
    /// touching rows.
    /// </summary>
    Task<bool> IndexExistsAsync(CancellationToken ct = default);
}
