using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Search.Application;

public class SearchQueryHandler(ISearchRepository repository)
    : IQueryHandler<ArticleSearchQuery, SearchResult>
{
    public Task<SearchResult> HandleAsync(ArticleSearchQuery query, CancellationToken ct)
    {
        return repository.SearchAsync(query, ct);
    }
}

public class GetArticleByIdQueryHandler(ISearchRepository repository)
    : IQueryHandler<GetArticleByIdQuery, Article?>
{
    public Task<Article?> HandleAsync(GetArticleByIdQuery query, CancellationToken ct)
    {
        return repository.GetByIdAsync(query.Id.ToString(), ct);
    }
}

public class GetAllArticlesQueryHandler(ISearchRepository repository)
    : IQueryHandler<GetAllArticlesQuery, PaginatedResult<Article>>
{
    public async Task<PaginatedResult<Article>> HandleAsync(GetAllArticlesQuery query, CancellationToken ct)
    {
        var result = await repository.SearchAsync(
            new ArticleSearchQuery(query.Query, query.Companies, query.Persons, query.Countries, query.Cities, query.Events, query.Tags, query.FromDate, query.ToDate, query.Page, query.PageSize),
            ct);
        return new PaginatedResult<Article>(result.Hits, result.Total, query.Page, query.PageSize);
    }
}
