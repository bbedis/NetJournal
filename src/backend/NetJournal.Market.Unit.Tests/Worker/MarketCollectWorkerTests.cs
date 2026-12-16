using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Worker;
using NetJournal.Shared;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Worker;

// The CronJob contract (decision #2): one pass, then the host stops so the process exits.
// Regression guard — the worker used to log and return without stopping the host, which
// would leave a `collect` pod running forever and, under `Forbid`, block every later run.
public class MarketCollectWorkerTests
{
    // ExecuteAsync is protected; this exposes it so the test drives one pass synchronously
    // instead of racing the host's background start.
    private sealed class TestableWorker(
        IDispatcher dispatcher, IConfiguration config,
        IHostApplicationLifetime lifetime, ILogger<MarketCollectWorker> logger)
        : MarketCollectWorker(dispatcher, config, lifetime, logger)
    {
        public Task RunAsync(CancellationToken ct) => ExecuteAsync(ct);
    }

    private static IConfiguration Config(params (string Key, string Value)[] entries)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (key, value) in entries)
            values[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static TestableWorker Build(
        IConfiguration config, IDispatcher dispatcher, IHostApplicationLifetime lifetime)
        => new(dispatcher, config, lifetime, NullLogger<MarketCollectWorker>.Instance);

    private static IDispatcher DispatcherThatSucceeds()
    {
        var dispatcher = Substitute.For<IDispatcher>();
        dispatcher.SendAsync(Arg.Any<CollectMarketCommand>(), Arg.Any<CancellationToken>())
            .Returns(new CollectMarketResult(3, 3));
        return dispatcher;
    }

    [Fact]
    public async Task NoInterval_RunsOnePass_ThenStopsTheHost()
    {
        var dispatcher = DispatcherThatSucceeds();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var worker = Build(Config(), dispatcher, lifetime);

        await worker.RunAsync(CancellationToken.None);

        await dispatcher.Received(1).SendAsync(Arg.Any<CollectMarketCommand>(), Arg.Any<CancellationToken>());
        lifetime.Received(1).StopApplication();
    }

    [Fact]
    public async Task FailedPass_StillStopsTheHost_AndSetsExitCode()
    {
        var dispatcher = Substitute.For<IDispatcher>();
        dispatcher.SendAsync(Arg.Any<CollectMarketCommand>(), Arg.Any<CancellationToken>())
            .Returns<Task<CollectMarketResult>>(_ => throw new InvalidOperationException("provider down"));

        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var worker = Build(Config(), dispatcher, lifetime);

        Environment.ExitCode = 0;
        await worker.RunAsync(CancellationToken.None);

        Environment.ExitCode.Should().Be(1);
        lifetime.Received(1).StopApplication();
    }

    [Fact]
    public async Task IntervalSet_WaitsBetweenPasses_ThenStopsTheHostWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        var passes = 0;

        var dispatcher = Substitute.For<IDispatcher>();
        dispatcher.SendAsync(Arg.Any<CollectMarketCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                passes++;
                // Cancelling from inside the pass proves the loop is interval-driven: it must
                // leave the pass, notice the cancellation and stop, rather than spin hot.
                cts.Cancel();
                return Task.FromResult(new CollectMarketResult(1, 1));
            });

        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var worker = Build(Config(("Market:PollingIntervalMinutes", "20")), dispatcher, lifetime);

        await worker.RunAsync(cts.Token);

        passes.Should().Be(1);
        lifetime.Received(1).StopApplication();
    }
}