using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Decorator over any <see cref="ISourceReader"/> that logs what one fetch of one source did, so a
/// cycle reads per source instead of only as a total. The four readers are pure parsers with no
/// logger in their constructors, so wrapping them here keeps this to one class plus one line in
/// <see cref="SourceReaderFactory"/> rather than touching every builder and reader.
/// </summary>
/// <param name="inner">The reader being wrapped.</param>
/// <param name="logger">Collector logger.</param>
/// <param name="sourceType">Reader type name ("rss", "api", "news", "scraper").</param>
/// <param name="name">Configured source name, when the registry row has one.</param>
/// <param name="url">Source URL. Logged instead of the name when the name is absent.</param>
public sealed class LoggingSourceReader(
    ISourceReader inner,
    ILogger<LoggingSourceReader> logger,
    string sourceType,
    string? name,
    string url) : ISourceReader
{
    public string SourceType => inner.SourceType;

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var articles = await inner.FetchAsync(maxItems, ct);
        var count = articles.Count();

        logger.LogInformation(
            "Source {Type} '{Label}' returned {Count} article(s) (per-source cap {Cap})",
            sourceType, name ?? url, count, maxItems);

        return articles;
    }
}