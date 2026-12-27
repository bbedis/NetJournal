using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NetJournal.Market.Domain.Abstractions;
using NSubstitute;

namespace NetJournal.Market.Integration.Tests;

/// <summary>
/// Test host for the real Program, with the one thing that must never happen in a test made
/// impossible instead of merely discouraged.
///
/// MarketDataProviderFactory builds wrappers over live hosts (eodhd.com, alphavantage.co,
/// query1.finance.yahoo.com, ...). Those quotas are shared with the developer's real console
/// calls: one accidental collect from a test burns the day's window and answers 429 to
/// everything behind it. So the registration is replaced by a substitute whose Create throws —
/// a test that reaches for a provider fails loudly rather than quietly spending quota.
///
/// The run mode is pinned for the same reason. Program.cs reads MARKET__RUNMODE from the
/// process environment before the host exists, so a collect in the developer's shell would
/// otherwise start a real collection worker inside the test run.
/// </summary>
public sealed class MarketApiFactory : WebApplicationFactory<Program>
{
    static MarketApiFactory()
    {
        Environment.SetEnvironmentVariable("MARKET__RUNMODE", "api");
        // Port 1 is never listening. Left unset, Development falls back to localhost:5672 —
        // which is the developer's real broker when the main stack is up, and a test run
        // would then publish into it. The cost is MassTransit retrying in the background.
        Environment.SetEnvironmentVariable("ConnectionStrings__RabbitMQ", "amqp://guest:guest@127.0.0.1:1/");
        // Port 1 is never listening, for the same reason as the broker above. Program.cs throws when
        // ConnectionStrings:Postgres is absent, so without this the host never builds and every test
        // in this suite fails before it asserts anything. Nothing here probes /health/ready, so the
        // dead port is never dialled — the check is registered, not run.
        Environment.SetEnvironmentVariable("ConnectionStrings__Postgres",
            "Host=127.0.0.1;Port=1;Database=netjournal;Username=netjournal;Password=netjournal");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            var registration = services.Single(d => d.ServiceType == typeof(IMarketDataProviderFactory));
            services.Remove(registration);

            var forbidden = Substitute.For<IMarketDataProviderFactory>();
            forbidden
                .Create(Arg.Any<string>())
                .Returns(_ =>
                    throw new InvalidOperationException(
                        "A test tried to open a live market provider call. Integration tests must " +
                        "not reach a real source API — it spends the shared quota and answers 429."));

            services.AddSingleton(forbidden);
        });
    }
}