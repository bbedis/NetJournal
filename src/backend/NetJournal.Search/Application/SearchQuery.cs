using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Search.Application;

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