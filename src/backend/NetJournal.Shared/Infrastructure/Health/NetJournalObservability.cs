using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace NetJournal.Shared.Infrastructure.Health;

/// <summary>
/// The health, telemetry and probe surface every service exposes, so the wiring is written once here
/// rather than copied into eight Program.cs files.
///
/// This lives in Shared because Shared now carries a FrameworkReference to Microsoft.AspNetCore.App
/// — the probes need Npgsql, which is confined to this layer, and IHealthChecksBuilder is an
/// ASP.NET Core type a plain class library cannot see.
///
/// Telemetry goes out over OpenTelemetry (OTLP), NOT the Prometheus text format: the app emits,
/// the OTel Collector decides where it lands, so swapping the backend is a collector-config change
/// and not a change to eight services. See docker/monitoring/ for that stack.
/// </summary>
public static class NetJournalObservability
{
    /// <summary>
    /// Registers only the probes a service actually has. A worker with no OpenSearch leg must not
    /// be marked unready by a cluster it never talks to, so each connection string is optional and
    /// absent ones simply register no check.
    ///
    /// The broker is deliberately NOT probed here. MassTransit registers its own BusHealthCheck for
    /// every bus — named "masstransit-bus", measured by HealthCheckRegistrationTests rather than
    /// assumed — so adding one would report the same RabbitMQ twice and make /health/ready ambiguous
    /// about which probe failed.
    ///
    /// LIMIT of that MassTransit check, from its BusControl.CheckHealth: a bus with no receive
    /// endpoint (the publish-only shape Annotator.Retry and the Collector use) yields an empty
    /// endpoint set, so it reports Healthy once the bus has Started WITHOUT probing the connection.
    /// It is meaningful for the consumers, where a faulted receive transport marks the endpoint
    /// Unhealthy. Do not read a healthy "masstransit-bus" on a publisher as proof the broker accepts
    /// connections.
    /// </summary>
    public static IServiceCollection AddNetJournalHealthChecks(
        this IServiceCollection services,
        string? postgresConnStr = null,
        string? openSearchUrl = null)
    {
        var checks = services.AddHealthChecks();
        if (!string.IsNullOrWhiteSpace(postgresConnStr))
            checks.AddCheck("postgres", new PostgresHealthCheck(postgresConnStr));
        if (!string.IsNullOrWhiteSpace(openSearchUrl))
            checks.AddCheck("opensearch", new OpenSearchHealthCheck(openSearchUrl));
        return services;
    }

    /// <summary>
    /// Traces and metrics for this process, exported over OTLP.
    ///
    /// service.name is seeded from the host's ApplicationName by AddOpenTelemetry, so each service
    /// is already distinguishable in the backend without a per-service configuration key.
    ///
    /// Logs are deliberately NOT wired: this project keeps its log sink in OpenSearch (Serilog) and
    /// duplicating logs into the telemetry backend would mean two places to look. Only traces and
    /// metrics are enabled, so only those export.
    ///
    /// KNOWN GAP — the broker hop is not traced. MassTransit's OpenTelemetry instrumentation is not
    /// referenced, so trace context does not survive a publish/consume boundary and a trace that
    /// spans Collector → queue → Annotator will appear as two unrelated traces. Worth fixing before
    /// reading traces as evidence about end-to-end latency.
    /// </summary>
    public static IHostApplicationBuilder AddNetJournalTelemetry(this IHostApplicationBuilder builder)
    {
        builder.AddOpenTelemetry()
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                // GC, thread-pool and exception counters. For a batch pipeline these say more than
                // request counts do: an annotator that is quietly allocating is visible here first.
                .AddRuntimeInstrumentation()
                .AddOtlpExporter());
        return builder;
    }

    /// <summary>
    /// /health/live probes nothing, so it stays green while a dependency is down — that is what
    /// distinguishes it from /health/ready.
    ///
    /// There is no /metrics endpoint any more: metrics leave over OTLP (see AddNetJournalTelemetry)
    /// instead of being scraped, so a Prometheus-style scrape target would 404 here.
    /// </summary>
    public static IEndpointRouteBuilder MapNetJournalObservability(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        endpoints.MapHealthChecks("/health/ready");
        return endpoints;
    }
}