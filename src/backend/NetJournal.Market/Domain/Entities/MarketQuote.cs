namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// One daily EOD quote row (market_quote) per instrument per day. UNIQUE(instrument_id,
/// quote_date) makes re-collection idempotent (ON CONFLICT DO UPDATE). <see cref="Provider"/>
/// is the provider name at write time (audit). <see cref="CollectedAt"/> drives the derived
/// quota accounting (used-day / used-month — plan decision #6).
/// </summary>
public record MarketQuote(
    Guid Id,
    Guid InstrumentId,
    DateOnly QuoteDate,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal Close,
    long? Volume,
    string? Currency,
    string Provider,
    DateTime CollectedAt);