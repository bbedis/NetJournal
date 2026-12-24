using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Application;

namespace NetJournal.Shared.Infrastructure.OpenSearch;

public interface ISearchRepository
{
    Task IndexAsync(Article article, CancellationToken ct = default);
    Task<Article?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<SearchResult> SearchAsync(ArticleSearchQuery query, CancellationToken ct = default);
}
