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

// The backfill/spike hook: Market:Articles:TargetDate travels in the command verbatim;
// unset, empty or unparseable all mean "the latest quote date" (null), never a crash.
public class MarketArticlesWorkerTests
{
    // ExecuteAsync is protected; this exposes it so the test drives one pass synchronously
    // (same pattern as MarketCollectWorkerTests).
    private sealed class TestableWorker(
        IDispatcher dispatcher, IHostApplicationLifetime lifetime,
        IConfiguration config, ILogger<MarketArticlesWorker> logger)
        : MarketArticlesWorker(dispatcher, lifetime, config, logger)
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

    private static IDispatcher Dispatcher()
    {
        var dispatcher = Substitute.For<IDispatcher>();
        dispatcher.SendAsync(Arg.Any<GenerateMarketArticlesCommand>(), Arg.Any<CancellationToken>())
            .Returns(new GenerateMarketArticlesResult(0, 0, 0));
        return dispatcher;
    }

    [Fact]
    public async Task TargetDateSet_TravelsInCommand()
    {
        var dispatcher = Dispatcher();
        var worker = new TestableWorker(
            dispatcher, Substitute.For<IHostApplicationLifetime>(),
            Config(("Market:Articles:TargetDate", "2026-12-17")),
            NullLogger<MarketArticlesWorker>.Instance);

        await worker.RunAsync(CancellationToken.None);

        await dispatcher.Received(1).SendAsync(
            Arg.Is<GenerateMarketArticlesCommand>(c => c.TargetDate == new DateOnly(2026, 12, 17)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TargetDateEmpty_StaysNull_AndStopsTheHost()
    {
        var dispatcher = Dispatcher();
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var worker = new TestableWorker(
            dispatcher, lifetime,
            Config(("Market:Articles:TargetDate", "")),
            NullLogger<MarketArticlesWorker>.Instance);

        await worker.RunAsync(CancellationToken.None);

        await dispatcher.Received(1).SendAsync(
            Arg.Is<GenerateMarketArticlesCommand>(c => c.TargetDate == null),
            Arg.Any<CancellationToken>());
        lifetime.Received(1).StopApplication();
    }

    // A quote that lands after a pass is still covered by the next one, so the loop must be
    // interval-driven rather than hot. Cancelling from inside the pass proves it leaves the
    // pass, notices the cancellation and stops (same shape as the collect worker's test).
    [Fact]
    public async Task IntervalSet_WaitsBetweenPasses_ThenStopsTheHostWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        var passes = 0;

        var dispatcher = Substitute.For<IDispatcher>();
        dispatcher.SendAsync(Arg.Any<GenerateMarketArticlesCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                passes++;
                cts.Cancel();
                return Task.FromResult(new GenerateMarketArticlesResult(1, 1, 0));
            });

        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var worker = new TestableWorker(
            dispatcher, lifetime,
            Config(("Market:Articles:PollingIntervalMinutes", "30")),
            NullLogger<MarketArticlesWorker>.Instance);

        await worker.RunAsync(cts.Token);

        passes.Should().Be(1);
        lifetime.Received(1).StopApplication();
    }
}