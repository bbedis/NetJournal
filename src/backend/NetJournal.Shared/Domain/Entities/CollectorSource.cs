namespace NetJournal.Shared.Domain.Entities;

/// <summary>
/// One collector source (collector_source): what to fetch, how often it is worth fetching, and
/// whose quota it spends from. <see cref="Url"/> is the <c>source_cache</c> key, so it stays
/// unique and keyless — an API key must never reach this row.
///
/// <see cref="ProviderId"/> points at the SHARED market_provider registry rather than a
/// collector-private one: the quota belongs to the API key, and one key can serve both Market and
/// the Collector, so two registries would each hold half the truth.
///
/// <see cref="Type"/> is a plain string (rss | api | scraper | news) because the Collector's
/// <c>ISourceReaderFactory</c> already dispatches on it case-insensitively; an enum here would add
/// a conversion and nothing else.
/// </summary>
public record CollectorSource(
    Guid Id,
    string Type,
    string Url,
    string? Name,
    int RateLimit,
    Guid? ProviderId,
    int? CadenceMinutes,
    string? CssSelector,
    string? ArticleXPath,
    bool Enabled);