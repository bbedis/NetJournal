using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Messaging;
using NetJournal.Collector.Worker;
using NetJournal.Shared;
using NSubstitute;
using Xunit;

namespace NetJournal.Collector.Unit.Tests.Worker;

// TDD for the 10-minute E2E scheduling (task 0): the collector must be able to run on a
// sub-hour cadence via Collector:PollingIntervalMinutes, which takes precedence over the
// legacy Collector:PollingIntervalHours. A fractional hour cannot be expressed through the
// int-valued hours key (GetValue<int> rounds "0.16" to 0 -> no-delay hot spin), so the
// minutes key is the only safe way to request 10 minutes.
public class CollectWorkerTests
{
    [Fact]
    public void ResolveInterval_PollingIntervalMinutes_Wins_Over_Hours()
    {
        // 10 minutes must win even when a 6h default is present.
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 10, pollingIntervalHours: 6);

        interval.Should().Be(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void ResolveInterval_Zero_Minutes_Falls_Back_To_Hours()
    {
        // Minutes unset (0) preserves production behaviour: the 6h hours default is used.
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 0, pollingIntervalHours: 6);

        interval.Should().Be(TimeSpan.FromHours(6));
    }

    [Fact]
    public void ResolveInterval_E2E_Ten_Minutes_Cadence_Is_Ten_Minutes()
    {
        // The exact value the E2E compose sets (COLLECTOR__POLLINGINTERVALMINUTES=10).
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 10, pollingIntervalHours: 0);

        interval.Should().Be(TimeSpan.FromMinutes(10));
        interval.Should().BeLessThan(TimeSpan.FromHours(1));
    }

    [Fact]
    public void ResolveInterval_Zero_Both_Returns_Hours_Default()
    {
        // No override at all -> the hours value is honored (here 6h default).
        var interval = CollectWorker.ResolveInterval(pollingIntervalMinutes: 0, pollingIntervalHours: 6);

        interval.Should().Be(TimeSpan.FromHours(6));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPassMaxParallelSources_FromConfig_ToCommand()
    {
        // The worker reads Collector:MaxParallelSources (default 2) and threads it into every
        // CollectArticlesCommand, so the parallel fan-out degree is config-driven and the handler
        // stays unit-testable without an IConfiguration. Capture the first cycle's command, then
        // stop the worker cleanly on cancellation.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Collector:MaxArticlesPerCycle"] = "3000",
                ["Collector:MaxParallelSources"] = "2",
                ["Collector:PollingIntervalHours"] = "6",
                ["Collector:PollingIntervalMinutes"] = "0",
            })
            .Build();

        // IDispatcher, because that is what the worker now takes: the handlers are scoped and the
        // worker is a singleton, so a direct handler injection is a captive dependency.
        var dispatcher = Substitute.For<IDispatcher>();
        CollectArticlesCommand? captured = null;
        var firstCycle = new TaskCompletionSource();
        dispatcher.SendAsync(Arg.Any<CollectArticlesCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                captured = ci.Arg<CollectArticlesCommand>();
                firstCycle.TrySetResult();
                return new CollectResult(0, 0);
            });

        var gate = Substitute.For<IBusReadyGate>();
        gate.IsReady.Returns(true);

        var cts = new CancellationTokenSource();
        // The scope factory is never touched here: the gate reports ready, so WaitForBusReady
        // returns before the first probe and IPublishEndpoint is never resolved.
        var worker = new CollectWorker(dispatcher, Substitute.For<IServiceScopeFactory>(), gate,
            config, NullLogger<CollectWorker>.Instance);

        await worker.StartAsync(cts.Token);
        await firstCycle.Task.WaitAsync(TimeSpan.FromSeconds(5)); // the first cycle issued a command
        cts.Cancel();
        await worker.StopAsync(CancellationToken.None);           // loop exits on cancellation

        captured.Should().NotBeNull();
        captured!.MaxArticles.Should().Be(3000);
        captured.MaxParallelSources.Should().Be(2);
        cts.Dispose();
    }
}
