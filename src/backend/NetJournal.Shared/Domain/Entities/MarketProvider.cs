namespace NetJournal.Shared.Domain.Entities;

/// <summary>
/// Provider registry row (market_provider): what we may call, how often, and the provider's
/// verified quota windows. <see cref="AuthHeader"/> stores the ENV VAR NAME holding the key —
/// never a key value (spec §7.2). Admin-editable, data not code.
///
/// Shared with the Collector, not owned by Market: the quota is a property of the API key and one
/// key can serve both services, so a per-service registry would each hold half the truth.
/// </summary>
public record MarketProvider(
    Guid Id,
    string Name,
    string BaseUrl,
    string? AuthHeader,
    int? RatePerMin,
    int? RatePerDay,
    int? RatePerMonth,
    bool Enabled,
    // How often a source on this key is worth fetching, independent of the global poll interval.
    // A FRESHNESS knob, not a quota — RatePerDay is the quota. Null = unscheduled. Read-only for
    // now: it is deliberately absent from UpdateAsync's SET list, so an admin edit cannot null it.
    int? CadenceMinutes = null);