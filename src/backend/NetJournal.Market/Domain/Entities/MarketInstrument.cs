namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// Curated instrument universe row (market_instrument): the symbol, what it is, where it
/// belongs geographically, and which provider serves it. <see cref="NextAttemptAt"/> is the
/// persisted cooldown (null = eligible now) — same pattern as source_cache's 429 state.
/// <see cref="MarketTz"/>/<see cref="MarketClose"/> are the instrument's exchange session
/// (IANA zone + local close time): the collect handler will not fetch while the session is
/// still open, so an intraday print can never be stored as the day's close. Both null (or an
/// unresolvable zone) = ungated, legacy +24h cadence. Seed-managed: the admin update path
/// does not carry them and the repository UPDATE deliberately excludes the columns.
/// </summary>
public record MarketInstrument(
    Guid Id,
    string Symbol,
    string Name,
    string Kind,
    string? Continent,
    string? Country,
    string? Currency,
    Guid ProviderId,
    string FetchFrequency,
    bool Enabled,
    DateTime? LastFetchedAt = null,
    DateTime? NextAttemptAt = null,
    string? MarketTz = null,
    TimeOnly? MarketClose = null);