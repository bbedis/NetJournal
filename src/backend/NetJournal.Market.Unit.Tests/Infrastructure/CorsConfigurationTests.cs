using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace NetJournal.Market.Unit.Tests.Infrastructure;

/// <summary>
/// Pins the configuration contract the deployment files depend on: Market's CORS code reads
/// <c>Cors:AllowedOrigins</c> (no <c>Market:</c> prefix — Market/Program.cs), and the compose
/// stack sets it as an environment variable. The two must agree, or the origin list is
/// silently empty and the browser blocks every call. A wrong key does not fail loudly, so it
/// is asserted here rather than left to a runtime surprise.
/// </summary>
/// <remarks>
/// These tests drive the real EnvironmentVariables provider, not AddInMemoryCollection: only
/// the former translates <c>__</c> into <c>:</c>, so an in-memory fixture would prove nothing
/// about what docker compose actually delivers. Process environment variables are global, so
/// every case is set, read and cleared inside ONE test rather than across parallel ones.
/// </remarks>
public class CorsConfigurationTests : IDisposable
{
    private const string Origin = "http://localhost:4200";

    private readonly string[] _touched =
    [
        "Cors__AllowedOrigins", "Cors__AllowedOrigins__0", "Market__Cors__AllowedOrigins",
    ];

    public void Dispose()
    {
        foreach (var name in _touched)
            Environment.SetEnvironmentVariable(name, null);
    }

    private static string[] ReadOrigins()
        => new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .Build()
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>() ?? [];

    [Fact]
    public void ScalarEnvVar_DoesNotBindToAStringArray()
    {
        // A single Cors__AllowedOrigins=<one url> yields an EMPTY array: the binder needs an
        // index per element. This is why the compose files use the indexed form below.
        Environment.SetEnvironmentVariable("Cors__AllowedOrigins", Origin);

        ReadOrigins().Should().BeEmpty();
    }

    [Fact]
    public void IndexedEnvVar_ReachesTheCorsSection()
    {
        Environment.SetEnvironmentVariable("Cors__AllowedOrigins__0", Origin);

        ReadOrigins().Should().Equal(Origin);
    }

    [Fact]
    public void PrefixedEnvVar_DoesNotReachTheCorsSection()
    {
        // The bug this test exists for: Market__Cors__AllowedOrigins lands on
        // Market:Cors:AllowedOrigins, which no code reads.
        Environment.SetEnvironmentVariable("Market__Cors__AllowedOrigins", Origin);

        ReadOrigins().Should().BeEmpty();
    }
}