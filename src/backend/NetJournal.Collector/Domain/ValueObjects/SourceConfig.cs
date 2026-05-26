namespace NetJournal.Collector.Domain.ValueObjects;

public record SourceConfig(
    string Type,
    string Url,
    int RateLimit,
    string? Name = null,
    string? CssSelector = null,
    string? ArticleXpath = null);
