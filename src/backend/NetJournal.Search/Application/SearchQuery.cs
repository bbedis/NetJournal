using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Search.Application;

public record ArticleSearchQuery(
    string? Query,           // full-text search on title/content
    string[]? Companies,     // filter by companies
    string[]? Persons,       // filter by persons
    string[]? Countries,     // filter by countries
    string[]? Cities,        // filter by cities
    string[]? Events,        // filter by events
    string[]? Tags,          // filter by tags
    string? FromDate,        // filter by date range start
    string? ToDate,          // filter by date range end
    int Page = 1,
    int PageSize = 20) : IQuery<SearchResult>;

public record SearchResult(IEnumerable<Article> Hits, int Total, SearchFacets Facets);
public record SearchFacets(
    string[] Companies,
    string[] Persons,
    string[] Countries,
    string[] Cities,
    string[] Events,
    string[] Tags);

public record GetArticleByIdQuery(Guid Id) : IQuery<Article?>;

public record GetAllArticlesQuery(
    string? Query = null,
    string[]? Companies = null,
    string[]? Persons = null,
    string[]? Countries = null,
    string[]? Cities = null,
    string[]? Events = null,
    string[]? Tags = null,
    string? FromDate = null,
    string? ToDate = null,
    int Page = 1,
    int PageSize = 20) : IQuery<PaginatedResult<Article>>;

public record PaginatedResult<T>(IEnumerable<T> Items, int Total, int Page, int PageSize);
