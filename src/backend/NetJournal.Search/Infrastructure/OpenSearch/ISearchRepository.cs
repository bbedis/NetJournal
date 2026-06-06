using NetJournal.Shared.Domain.Entities;
using NetJournal.Search.Application;

namespace NetJournal.Search.Infrastructure.OpenSearch;

public interface ISearchRepository
{
    Task IndexAsync(Article article, CancellationToken ct = default);
    Task<Article?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<SearchResult> SearchAsync(ArticleSearchQuery query, CancellationToken ct = default);
}
