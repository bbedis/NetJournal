namespace NetJournal.Market.Application;

// HTTP contract DTOs. Commands and queries are NEVER endpoint parameters (CLAUDE.md /
// SPEC.md invariant I2) — the route binds one of these and builds the command inside,
// exactly as NetJournal.Search does with ArticleSearchRequest (SearchRequests.cs).

public record ProviderRequest(
    string Name,
    string BaseUrl,
    string? AuthHeader = null,
    int? RatePerMin = null,
    int? RatePerDay = null,
    int? RatePerMonth = null,
    bool Enabled = true);

// Draft article edit. Both fields are optional so a caller may send just the one it changed
// (the admin dialog edits body only); anything not editable lives on the entity, not here.
public record ArticleUpdateRequest(string? Title = null, string? Body = null);

public record InstrumentRequest(
    string Symbol,
    string Name,
    string Kind,
    string? Continent = null,
    string? Country = null,
    string? Currency = null,
    Guid ProviderId = default,
    string FetchFrequency = "daily",
    bool Enabled = true);