namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// Provider registry row (market_provider): what we may call, how often, and the provider's
/// verified quota windows. <see cref="AuthHeader"/> stores the ENV VAR NAME holding the key —
/// never a key value (spec §7.2). Admin-editable, data not code.
/// </summary>
public record MarketProvider(
    Guid Id,
    string Name,
    string BaseUrl,
    string? AuthHeader,
    int? RatePerMin,
    int? RatePerDay,
    int? RatePerMonth,
    bool Enabled);