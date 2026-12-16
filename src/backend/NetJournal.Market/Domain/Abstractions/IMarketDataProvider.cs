using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

/// <summary>
/// One free-provider wrapper boundary (rule I1: no provider HttpClient outside Infrastructure).
/// Implementations are resolved by <c>market_provider.name</c> via
/// <see cref="MarketDataProviderFactory"/>; the collect handler depends on this interface only.
/// </summary>
public interface IMarketDataProvider
{
    /// <summary>Provider registry name this wrapper serves ("frankfurter", "eodhd", ...).</summary>
    string ProviderName { get; }

    /// <summary>
    /// Fetch the latest daily quote for <paramref name="symbol"/> from this provider.
    /// Throws <see cref="MarketProviderException"/> on HTTP 429 / quota exhaustion so the
    /// handler can persist a cooldown without any in-run delay.
    /// </summary>
    Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default);
}

/// <summary>
/// Typed provider failure carrying the server-indicated delay when one is known (429
/// Retry-After), so the collect handler can persist a cooldown instead of retrying in-run.
/// </summary>
public class MarketProviderException(string message, TimeSpan? retryAfter = null)
    : Exception(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}