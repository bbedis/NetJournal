using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared;

namespace NetJournal.Market.Application;

// CQRS surface for the management API (all /api/market/*). Commands/queries are never exposed
// as endpoint params (house rule); validators live in Validators/.

public record GetProvidersQuery : IQuery<IEnumerable<MarketProvider>>;

public record GetProviderByIdQuery(Guid Id) : IQuery<MarketProvider?>;

public record CreateProviderCommand(
    string Name,
    string BaseUrl,
    string? AuthHeader,
    int? RatePerMin,
    int? RatePerDay,
    int? RatePerMonth,
    bool Enabled) : ICommand<MarketProvider>;

public record UpdateProviderCommand(
    Guid Id,
    string Name,
    string BaseUrl,
    string? AuthHeader,
    int? RatePerMin,
    int? RatePerDay,
    int? RatePerMonth,
    bool Enabled) : ICommand<MarketProvider>;

public record DeleteProviderCommand(Guid Id) : ICommand<bool>;

public record GetInstrumentsQuery : IQuery<IEnumerable<MarketInstrument>>;

public record GetInstrumentByIdQuery(Guid Id) : IQuery<MarketInstrument?>;

public record CreateInstrumentCommand(
    string Symbol,
    string Name,
    string Kind,
    string? Continent,
    string? Country,
    string? Currency,
    Guid ProviderId,
    string FetchFrequency,
    bool Enabled) : ICommand<MarketInstrument>;

public record UpdateInstrumentCommand(
    Guid Id,
    string Symbol,
    string Name,
    string Kind,
    string? Continent,
    string? Country,
    string? Currency,
    Guid ProviderId,
    string FetchFrequency,
    bool Enabled) : ICommand<MarketInstrument>;

public record DeleteInstrumentCommand(Guid Id) : ICommand<bool>;

public record TestInstrumentCommand(Guid Id) : ICommand<MarketQuote>;

public record GetQuotesQuery(Guid InstrumentId, DateOnly? From, DateOnly? To) : IQuery<IEnumerable<MarketQuote>>;

public record GetRunsQuery : IQuery<IEnumerable<MarketRun>>;

public record TriggerCollectCommand : ICommand<CollectMarketResult>;

public record GetArticlesQuery : IQuery<IEnumerable<MarketArticle>>;

/// <summary>
/// Published rows only, optionally narrowed to one language. The public app reads through this —
/// drafts and rejected text must never reach it, so the filter is not a caller-supplied parameter.
/// </summary>
public record GetPublishedArticlesQuery(string? Language) : IQuery<IEnumerable<MarketArticle>>;

/// <summary>One published row by id, or null when the row is missing or not published.</summary>
public record GetPublishedArticleQuery(Guid Id) : IQuery<MarketArticle?>;

/// <summary>
/// The notes a home page rail carries: one per subject, newest session first, each with the
/// subject's move on that session, only those clearing <see cref="MinMovePct"/>.
/// </summary>
public record GetArticleSubjectsQuery(
    string Language, decimal MinMovePct, int Count) : IQuery<IEnumerable<ArticleSubject>>;

public record PublishArticleCommand(Guid Id) : ICommand<MarketArticle?>;

public record RejectArticleCommand(Guid Id) : ICommand<MarketArticle?>;

public record UpdateArticleCommand(Guid Id, string? Title, string? Body) : ICommand<MarketArticle?>;

/// <summary>
/// Rewrite one draft from freshly gathered context — new quotes, new headlines — so the note
/// reflects what is happening now rather than what was known when it was first drafted.
/// </summary>
public record RegenerateArticleCommand(Guid Id) : ICommand<MarketArticle?>;