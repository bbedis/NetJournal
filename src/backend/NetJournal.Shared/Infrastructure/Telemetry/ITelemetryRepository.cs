namespace NetJournal.Shared.Infrastructure.Telemetry;

/// <summary>
/// One measured unit of work, as the pipeline or the collector reports it. Written to its own
/// OpenSearch index so a dashboard can answer "how long did this take, and did it fail" from real
/// data — console output is gone the moment the container is, and until now nothing in Postgres
/// carried a duration either (only market_collection_run did, and only for the market chain).
/// </summary>
/// <param name="Kind">"command" or "query" for pipeline work; "source" for one fetch of one source.</param>
/// <param name="Name">Request type name, or the source's configured name (its URL when it has none).</param>
/// <param name="DurationMs">Wall-clock milliseconds the work took — recorded on failure too.</param>
/// <param name="Success">False when the work threw; <see cref="Error"/> then carries the exception type.</param>
/// <param name="Provider">Market/news provider name when the work sat behind one, else null.</param>
/// <param name="SourceType">Reader type ("rss", "api", "news", "scraper") for sources, else null.</param>
/// <param name="Error">
/// Exception TYPE NAME only, never the message. Several providers carry their API key in the query
/// string (newsapi's <c>?apiKey=</c>), and an exception message can embed the request URI — so a
/// message would put a live credential into an index that Dashboards serves to anyone with the URL.
/// </param>
public sealed record TelemetryEvent(
    string Kind,
    string Name,
    long DurationMs,
    bool Success,
    string? Provider = null,
    string? SourceType = null,
    string? Error = null);

public interface ITelemetryRepository
{
    /// <summary>
    /// Awaited rather than fire-and-forget: a dropped event is a hole in the dashboard, and one
    /// local HTTP POST costs less than the lifetime management a background queue needs. The
    /// wrapper swallows its own failures, so a slow or unreachable OpenSearch costs latency here
    /// and never fails the cycle it was measuring.
    /// </summary>
    Task RecordAsync(TelemetryEvent telemetry, CancellationToken ct = default);
}

/// <summary>
/// The stand-in for a service with no OpenSearch endpoint. It exists so that a caller which takes
/// <see cref="ITelemetryRepository"/> as a constructor argument — the Collector's reader factory —
/// still resolves: without it, a missing observability endpoint would stop the whole service from
/// starting, which is a worse outcome than having no timings.
/// </summary>
public sealed class DroppingTelemetryRepository : ITelemetryRepository
{
    public Task RecordAsync(TelemetryEvent telemetry, CancellationToken ct = default) => Task.CompletedTask;
}