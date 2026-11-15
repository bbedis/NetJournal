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
    int? Year = null,        // date drilldown level 1 (UTC)
    int? Month = null,       // date drilldown level 2 (UTC)
    int? Day = null,         // date drilldown level 3 (UTC)
    int Page = 1,
    int PageSize = 20) : IQuery<SearchResult>;

public record SearchResult(IEnumerable<Article> Hits, int Total, SearchFacets Facets);
public record SearchFacets(
    string[] Companies,
    string[] Persons,
    string[] Countries,
    string[] Cities,
    string[] Events,
    string[] Tags,
    // Date drilldown facets (optional trailing params → existing 6-arg call sites keep compiling).
    // `[]` is not a valid compile-time default for record params (CS1736); the only production
    // constructor (SearchRepository) always passes explicit arrays — old 6-arg test constructions
    // simply leave these unset.
    int[] Years = default!,
    int[] Months = default!,
    int[] Days = default!);

public record GetArticleByIdQuery(Guid Id) : IQuery<Article?>;

public record GetAllArticlesQuery(
    string? Query = null,
    string[]? Companies = null,
    string[]? Persons = null,
    string[]? Countries = null,
    string[]? Cities = null,
    string[]? Events = null,
    string[]? Tags = null,
    int? Year = null,
    int? Month = null,
    int? Day = null,
    int Page = 1,
    int PageSize = 20) : IQuery<PaginatedResult<Article>>;

public record PaginatedResult<T>(IEnumerable<T> Items, int Total, int Page, int PageSize);
