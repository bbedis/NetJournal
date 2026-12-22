namespace NetJournal.Collector.Domain.ValueObjects;

public record SourceConfig(
    string Type,
    string Url,
    int RateLimit,
    string? Name = null,
    string? CssSelector = null,
    string? ArticleXpath = null,
    // Only read when Type = "news": picks the provider's response shape and the env var
    // holding its key. Null means the provider needs no key (GDELT-style).
    string? Provider = null,
    // How long to wait before this source may be fetched again, independent of the global poll
    // interval. Null = unscheduled = polled on every cycle (every existing source's behavior).
    // Only news sources set it today: a free-tier API key carries a daily quota, an RSS feed does not.
    int? CadenceMinutes = null,
    // Which row of the SHARED provider registry this source spends from, and that provider's daily
    // allowance. Both null = no provider = no quota gate, which is every RSS feed. The cadence is a
    // freshness knob; this is the allowance, and it is what closes the gate when the key is spent.
    Guid? ProviderId = null,
    int? RatePerDay = null);
