using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using NetJournal.Shared.Infrastructure.Health;
using Xunit;

namespace NetJournal.Shared.Unit.Tests.Health;

// Phase 0 of the monitoring plan requires a real dependency check per external system. Two of the
// three (Postgres, OpenSearch) are registered by AddNetJournalHealthChecks. RabbitMQ is the third,
// and MassTransit is expected to register its own BusHealthCheck for it — this test exists to
// settle that empirically instead of assuming it. If MassTransit's check is NOT here, the RabbitMQ
// leg has to be added explicitly; if it is, adding a second one would only report the same broker
// twice under two names.
public class HealthCheckRegistrationTests
{
    private static string[] RegisteredNames(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>();
        return options.Value.Registrations.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void AddNetJournalHealthChecks_Registers_Both_Dependencies_When_Given()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNetJournalHealthChecks(
            "Host=localhost;Database=netjournal;Username=netjournal;Password=netjournal",
            "http://localhost:9200");

        RegisteredNames(services).Should().BeEquivalentTo(["postgres", "opensearch"]);
    }

    [Fact]
    public void AddNetJournalHealthChecks_Skips_A_Dependency_It_Was_Not_Given()
    {
        // Annotator.Retry has no OpenSearch leg, so probing a cluster it never talks to would mark
        // it unready for nothing. Passing null must omit the check rather than register a broken one.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNetJournalHealthChecks("Host=localhost;Database=netjournal;Username=netjournal;Password=netjournal");

        RegisteredNames(services).Should().ContainSingle().Which.Should().Be("postgres");
    }

    [Fact]
    public void AddNetJournalHealthChecks_With_No_Arguments_Registers_Nothing()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNetJournalHealthChecks();

        RegisteredNames(services).Should().BeEmpty();
    }

    [Fact]
    public void MassTransit_Registers_Its_Own_Broker_HealthCheck()
    {
        // The claim under test, and it is now MEASURED rather than assumed: MassTransit's
        // ConfigureBusHealthCheckServiceOptions adds one BusHealthCheck per bus instance as soon as
        // AddMassTransit and AddHealthChecks have both run. The name is "masstransit-bus" — not
        // "rabbitmq", which is what a first guess would have written. Registration only: the bus is
        // never resolved, so no broker is contacted and this needs neither Docker nor RabbitMQ.
        //
        // LIMIT worth keeping: per MassTransit's BusControl.CheckHealth, a bus with NO receive
        // endpoint (the publish-only shape Annotator.Retry and the Collector use) yields an empty
        // endpoint set, so once the bus has Started this reports Healthy without probing the broker
        // connection at all. It is meaningful for the consumers (Annotator, Indexer), where a faulted
        // receive transport marks the endpoint Unhealthy. Do not read "masstransit-bus: Healthy" on
        // a publisher as proof that RabbitMQ is accepting connections.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNetJournalHealthChecks();
        services.AddMassTransit(x => x.UsingRabbitMq(
            (_, cfg) => cfg.Host("amqp://guest:guest@localhost:5672/")));

        RegisteredNames(services).Should().ContainSingle().Which.Should().Be("masstransit-bus");
    }

    [Fact]
    public void AddNetJournalHealthChecks_Does_Not_Register_A_Broker_Check_Itself()
    {
        // The broker leg belongs to MassTransit, not to this extension: registering a second probe
        // would report the same RabbitMQ twice under two names and make /health/ready lie about
        // which one failed. This pins the division of labour.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNetJournalHealthChecks("Host=localhost", "http://localhost:9200");

        RegisteredNames(services).Should().NotContain("masstransit-bus");
    }
}