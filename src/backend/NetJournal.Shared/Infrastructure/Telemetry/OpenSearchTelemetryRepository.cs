using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetJournal.Shared.Application;
using OpenSearch.Client;

namespace NetJournal.Shared.Infrastructure.Telemetry;

/// <summary>
/// The document shape written per event. Field names serialise camelCase, matching the
/// <c>netjournal-articles</c> index — verified against the live mapping on 2026-12-26, which is why
/// this record's properties are PascalCase in C# and arrive lowercase in OpenSearch.
/// </summary>
public sealed class TelemetryDocument
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public long DurationMs { get; set; }
    public bool Success { get; set; }
    public string? Provider { get; set; }
    public string? SourceType { get; set; }
    public string? Error { get; set; }

    /// <summary>Stamped here, not by the caller: one place owns "when", so no caller can pass a default.</summary>
    public DateTime AtUtc { get; set; }
}

/// <summary>
/// Writes telemetry into its own OpenSearch index behind the house abstraction (rule I1): no caller
/// outside this file touches <c>OpenSearch.Client</c>. Every failure is swallowed on purpose — a
/// telemetry write that breaks the pipeline it was measuring is worse than no telemetry at all.
///
/// ONE INDEX PER UTC DAY, named <c>netjournal-telemetry-&lt;yyyy-MM-dd&gt;</c>. That is what makes
/// retention a one-line policy instead of a cleanup job: <c>docker/opensearch-retain.sh</c> installs
/// an index template that attaches a 30-day ISM policy to every index of that shape, and a
/// non-rollover index's delete phase measures its age from its own creation date — so "the last 30
/// days, older gone" needs no rollover alias and no data stream.
/// </summary>
public sealed class OpenSearchTelemetryRepository : ITelemetryRepository
{
    private readonly OpenSearchClient _client;
    private readonly string _indexPrefix;
    private readonly ILogger<OpenSearchTelemetryRepository> _logger;

    public OpenSearchTelemetryRepository(
        IOptions<SearchOptions> options, string openSearchUrl, ILogger<OpenSearchTelemetryRepository> logger)
    {
        // The prefix, not a finished name: the day is appended per write so a long-running worker
        // crosses midnight without pinning every later event to the day it started on.
        _indexPrefix = options.Value.TelemetryIndexName ?? "netjournal-telemetry";
        _client = new OpenSearchClient(new ConnectionSettings(new Uri(openSearchUrl)));
        _logger = logger;
    }

    public async Task RecordAsync(TelemetryEvent telemetry, CancellationToken ct = default)
    {
        // Evaluated per call, not cached at construction: a collector that runs for hours must not
        // write its 23:59 events into yesterday's index.
        var indexName = $"{_indexPrefix}-{DateTime.UtcNow:yyyy-MM-dd}";
        try
        {
            var response = await _client.IndexAsync(
                new TelemetryDocument
                {
                    Kind = telemetry.Kind,
                    Name = telemetry.Name,
                    DurationMs = telemetry.DurationMs,
                    Success = telemetry.Success,
                    Provider = telemetry.Provider,
                    SourceType = telemetry.SourceType,
                    Error = telemetry.Error,
                    AtUtc = DateTime.UtcNow
                },
                i => i.Index(indexName),
                ct);

            // Not thrown: an invalid response is a lost data point, not a failed cycle.
            if (!response.IsValid)
                _logger.LogWarning(
                    "Telemetry event {Kind}/{Name} was not written to {Index}: {Detail}",
                    telemetry.Kind, telemetry.Name, indexName, response.DebugInformation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Telemetry event {Kind}/{Name} could not be written to {Index}",
                telemetry.Kind, telemetry.Name, indexName);
        }
    }
}