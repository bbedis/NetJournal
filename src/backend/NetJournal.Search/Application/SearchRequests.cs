namespace NetJournal.Search.Application;

public record ArticleSearchRequest(
    string? Query,
    string[]? Companies,
    string[]? Persons,
    string[]? Countries,
    string[]? Cities,
    string[]? Events,
    string[]? Tags,
    string? FromDate,
    string? ToDate,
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
    string? FromDate = null,
    string? ToDate = null,
    int Page = 1,
    int PageSize = 20);
