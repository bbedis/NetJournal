using System.Diagnostics;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Telemetry;

namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Decorator over any <see cref="ISourceReader"/> that measures and logs what one fetch of one
/// source did, so a cycle reads per source instead of only as a total. The four readers are pure
/// parsers with no logger in their constructors, so wrapping them here keeps this to one class plus
/// one line in <see cref="SourceReaderFactory"/> rather than touching every builder and reader.
///
/// It also records the duration to telemetry: the command-level timing from TimingBehavior says a
/// cycle took N seconds, and this is what says WHICH of the ~40 sources spent it — including the
/// ones that failed, since the fetch is timed before the exception is allowed to escape.
/// </summary>
/// <param name="inner">The reader being wrapped.</param>
/// <param name="logger">Collector logger.</param>
/// <param name="telemetry">Where the duration is recorded. Never null: the factory only builds this
/// reader when telemetry is wired, so a null here would be a wiring bug rather than a state.</param>
/// <param name="sourceType">Reader type name ("rss", "api", "news", "scraper").</param>
/// <param name="name">Configured source name, when the registry row has one.</param>
/// <param name="url">Source URL. Logged instead of the name when the name is absent.</param>
/// <param name="provider">Market/news provider name, when this source spends a provider's quota.</param>
public sealed class LoggingSourceReader(
    ISourceReader inner,
    ILogger<LoggingSourceReader> logger,
    ITelemetryRepository telemetry,
    string sourceType,
    string? name,
    string url,
    string? provider = null) : ISourceReader
{
    public string SourceType => inner.SourceType;

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var label = name ?? url;
        var started = Stopwatch.GetTimestamp();
        try
        {
            var articles = await inner.FetchAsync(maxItems, ct);
            var count = articles.Count();

            logger.LogInformation(
                "Source {Type} '{Label}' returned {Count} article(s) (per-source cap {Cap})",
                sourceType, label, count, maxItems);

            await RecordAsync(started, label, succeeded: true, error: null);
            return articles;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Recorded, then RETHROWN — the caller (CollectArticlesHandler) owns per-source
            // isolation and must still see the failure to skip this source and keep the others.
            await RecordAsync(started, label, succeeded: false, error: ex.GetType().Name);
            throw;
        }
    }

    private async Task RecordAsync(long started, string label, bool succeeded, string? error)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        await telemetry.RecordAsync(new TelemetryEvent(
            Kind: "source",
            Name: label,
            DurationMs: (long)elapsed.TotalMilliseconds,
            Success: succeeded,
            Provider: provider,
            SourceType: sourceType,
            Error: error));
    }
}