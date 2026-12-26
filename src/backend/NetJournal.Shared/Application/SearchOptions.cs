namespace NetJournal.Shared.Application;

public record SearchOptions
{
    public string? IndexName { get; set; }

    // The pipeline-timing index, kept separate from the article index on purpose: an article is
    // queried by readers, a timing by a dashboard, and they expire on different clocks (30 days for
    // timings via ILM, none for articles). Null = the default name.
    public string? TelemetryIndexName { get; set; }
}
