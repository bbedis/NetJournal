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
    string? Provider = null);
