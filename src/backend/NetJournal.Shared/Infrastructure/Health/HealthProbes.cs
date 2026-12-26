using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace NetJournal.Shared.Infrastructure.Health;

/// <summary>
/// Postgres reachability, for /health/ready.
///
/// It lives in this layer rather than in a service's Program.cs because Npgsql is confined here: a
/// probe written in a handler or a worker would put a third-party using outside the wrapper, which
/// is the one thing the abstraction rule forbids. SELECT 1 on a fresh connection — deliberately
/// not a query against articles, so a health endpoint never reads user data.
///
/// The probe is an IHealthCheck, not an extension on IHealthChecksBuilder: that builder type ships
/// in the ASP.NET Core shared framework, which this class library does not reference. The web
/// projects register the instance; nothing here needs the framework.
/// </summary>
public sealed class PostgresHealthCheck(string connectionString) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            // Exception TYPE NAME only, never the message: an Npgsql failure can carry the
            // connection string, and this result is served over HTTP. Same reasoning as
            // TelemetryEvent.Error, which records the type for the same reason.
            return HealthCheckResult.Unhealthy(ex.GetType().Name);
        }
    }
}

/// <summary>
/// OpenSearch reachability, for /health/ready, over plain HTTP against the configured node URL.
///
/// Deliberately NOT OpenSearchClient.PingAsync: that response type's members are not documented in
/// the 2.4.0 package, so a probe written against them would be a guess. A GET to the node root
/// answers the question this endpoint actually asks — is the cluster there — and it works when the
/// index is empty or missing. It does not verify a mapping or cluster health.
/// </summary>
public sealed class OpenSearchHealthCheck(string url) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await http.GetAsync(
                url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            // Any HTTP answer means the node answered. A 401 would mean it is up but gated, which
            // is still a reachable cluster, so only a transport failure counts as unhealthy.
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Healthy($"node answered {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            // Type name only, as above: the URL can carry credentials.
            return HealthCheckResult.Unhealthy(ex.GetType().Name);
        }
    }
}