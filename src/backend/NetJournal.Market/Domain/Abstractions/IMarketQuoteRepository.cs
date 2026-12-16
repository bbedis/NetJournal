using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

public interface IMarketQuoteRepository
{
    /// <summary>
    /// Idempotent upsert on (instrument_id, quote_date): a re-collection rewrites the row
    /// (ON CONFLICT DO UPDATE) instead of duplicating it.
    /// </summary>
    Task UpsertAsync(MarketQuote quote, CancellationToken ct = default);

    Task<IEnumerable<MarketQuote>> GetByInstrumentAsync(Guid instrumentId, CancellationToken ct = default);

    /// <summary>
    /// Quotes collected at or after the given instant — the derived quota accounting
    /// (used-day / used-month windows over market_quote.collected_at, plan decision #6).
    /// </summary>
    Task<int> CountCollectedSinceAsync(DateTime sinceUtc, CancellationToken ct = default);
}