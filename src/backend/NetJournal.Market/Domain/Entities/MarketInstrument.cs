namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// Curated instrument universe row (market_instrument): the symbol, what it is, where it
/// belongs geographically, and which provider serves it. <see cref="NextAttemptAt"/> is the
/// persisted cooldown (null = eligible now) — same pattern as source_cache's 429 state.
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
    DateTime? NextAttemptAt = null);