namespace NetJournal.Search.Application;

public record ArticleSearchRequest(
    string? Query,
    string[]? Companies,
    string[]? Persons,
    string[]? Countries,
    string[]? Cities,
    string[]? Events,
    string[]? Tags,
    int? Year = null,
    int? Month = null,
    int? Day = null,
    int Page = 1,
    int PageSize = 20);

public record GetArticlesRequest(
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
    int PageSize = 20);
