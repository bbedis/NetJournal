using Serilog;
using Serilog.Sinks.OpenSearch;

namespace NetJournal.Shared.Infrastructure.Logging;

/// <summary>
/// Ships application logs to OpenSearch so they outlive the container. Console output is gone the
/// moment the pod is; this is the durable copy, retained 7 days by the ISM policy that
/// <c>docker/opensearch-retain.sh</c> installs.
///
/// It is a SEPARATE index from the timings (<c>netjournal-telemetry-*</c>): a log line is free text
/// from anywhere in the process, a timing is one measured unit of work, and they are queried by
/// different things on different clocks.
/// </summary>
public static class OpenSearchLogSink
{
    /// <summary>
    /// Daily, matching the <c>netjournal-logs-*</c> index template. The retention policy measures an
    /// index's age from its own creation date, so one index per day plus a 7-day policy yields
    /// exactly "the last 7 days, older gone" with no rollover to manage.
    /// </summary>
    public const string DailyIndexFormat = "netjournal-logs-{0:yyyy.MM.dd}";

    /// <summary>
    /// Adds the OpenSearch sink when — and only when — an endpoint is configured. A service with no
    /// endpoint keeps logging to console exactly as before rather than failing at startup, so this
    /// is safe to call from every service's bootstrap regardless of whether it touches OpenSearch.
    /// </summary>
    /// <param name="config">The logger under construction.</param>
    /// <param name="nodeUrl">OpenSearch endpoint, or null/empty to leave the sink out.</param>
    /// <param name="indexFormat">Index name pattern; defaults to the daily one above.</param>
    public static LoggerConfiguration WriteLogsToOpenSearch(
        this LoggerConfiguration config, string? nodeUrl, string indexFormat = DailyIndexFormat)
    {
        if (string.IsNullOrWhiteSpace(nodeUrl))
            return config;

        return config.WriteTo.OpenSearch(new OpenSearchSinkOptions(new Uri(nodeUrl))
        {
            IndexFormat = indexFormat,

            // Deliberately FALSE. The sink can register its own index template, and it carries no
            // ISM policy — so if it won, these indices would never expire and the 7-day retention
            // would be a lie. docker/opensearch-retain.sh owns this index shape instead; that
            // template is what attaches the policy.
            AutoRegisterTemplate = false,
        });
    }
}