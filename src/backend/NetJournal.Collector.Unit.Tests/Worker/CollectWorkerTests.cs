using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Messaging;
using NetJournal.Collector.Worker;
using NetJournal.Shared;
using NSubstitute;
using Xunit;

namespace NetJournal.Collector.Unit.Tests.Worker;

// TDD for the two cadences CollectWorker supports. The DEFAULT is the K8s CronJob contract:
// Collector:PollingIntervalMinutes unset means ONE cycle then StopApplication(), so the CronJob pod
// completes and a failed cycle is visible as a non-zero exit code. An explicit value (>0) keeps the
// in-process loop that the dev compose and e2e.full rely on — a fractional hour cannot be expressed
// through the int-valued PollingIntervalHours key (GetValue<int> rounds "0.16" to 0), which is why
// minutes is the only safe way to request a sub-hour cadence.
public class CollectWorkerTests
{
    // The dev/e2e compose cadence. Kept as a literal because it is the value those files set.
    private const string LoopingMinutes = "10";

    private sealed record Harness(
        CollectWorker Worker,
        Func<int> Cycles,
        IHostApplicationLifetime Lifetime,
        TaskCompletionSource FirstCycle,
        TaskCompletionSource Stopped);

    private static IConfiguration Config(params (string Key, string Value)[] entries)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(e => e.Key, e => (string?)e.Value))
            .Build();

    private static Harness Build(IConfiguration config, bool fail = false)
    {
        // IDispatcher, because that is what the worker takes: the handlers are scoped and the worker
        // is a singleton, so a direct handler injection is a captive dependency.
        var dispatcher = Substitute.For<IDispatcher>();
        var cycles = 0;
        var firstCycle = new TaskCompletionSource();

        void Tick()
        {
            Interlocked.Increment(ref cycles);
            firstCycle.TrySetResult();
        }

        if (fail)
            dispatcher.SendAsync(Arg.Any<CollectArticlesCommand>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    Tick();
                    return Task.FromException<CollectResult>(new InvalidOperationException("broker blip"));
                });
        else
            dispatcher.SendAsync(Arg.Any<CollectArticlesCommand>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    Tick();
                    return new CollectResult(0, 0);
                });

        var gate = Substitute.For<IBusReadyGate>();
        gate.IsReady.Returns(true);

        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var stopped = new TaskCompletionSource();
        // StopApplication is the signal that ExecuteAsync returned, so awaiting it is how a test
        // knows the one-pass run finished instead of racing the background task.
        lifetime.When(x => x.StopApplication()).Do(_ => stopped.TrySetResult());

        var worker = new CollectWorker(
            dispatcher, Substitute.For<IServiceScopeFactory>(), gate, config, lifetime,
            NullLogger<CollectWorker>.Instance);

        return new Harness(worker, () => Volatile.Read(ref cycles), lifetime, firstCycle, stopped);
    }

    [Fact]
    public async Task ExecuteAsync_IntervalUnset_Runs_OneCycle_And_Stops_TheHost()
    {
        // The CronJob contract. PollingIntervalMinutes is deliberately absent: an unset value must
        // give one pass, because a CronJob that forgets the env must not loop forever.
        var h = Build(Config(("Collector:MaxArticlesPerCycle", "3000")));

        await h.Worker.StartAsync(CancellationToken.None);
        await h.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await h.Worker.StopAsync(CancellationToken.None);

        h.Cycles().Should().Be(1);
        h.Lifetime.Received(1).StopApplication();
    }

    [Fact]
    public async Task ExecuteAsync_FailedCycle_SetsExitCodeOne_When_OnePass()
    {
        // A one-pass run has no next tick, so a failed cycle must not exit 0 — the CronJob's Job
        // object is the only place a scheduled run can report failure.
        var previous = Environment.ExitCode;
        try
        {
            var h = Build(Config(), fail: true);

            await h.Worker.StartAsync(CancellationToken.None);
            await h.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await h.Worker.StopAsync(CancellationToken.None);

            Environment.ExitCode.Should().Be(1);
        }
        finally
        {
            // Never leak a non-zero code into the rest of the test process.
            Environment.ExitCode = previous;
        }
    }

    [Fact]
    public async Task ExecuteAsync_IntervalSet_KeepsLooping_UntilCancellation()
    {
        // The dev/e2e shape: an explicit interval must NOT stop the host, or the compose container
        // would exit after its first cycle.
        var h = Build(Config(("Collector:PollingIntervalMinutes", LoopingMinutes)));

        var cts = new CancellationTokenSource();
        await h.Worker.StartAsync(cts.Token);
        await h.FirstCycle.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cts.Cancel();
        await h.Worker.StopAsync(CancellationToken.None);

        h.Lifetime.DidNotReceive().StopApplication();
        cts.Dispose();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPassMaxArticles_And_MaxParallelSources_ToCommand()
    {
        // The worker reads Collector:MaxArticlesPerCycle / MaxParallelSources and threads them into
        // every CollectArticlesCommand, so the fan-out degree is config-driven and the handler stays
        // unit-testable without an IConfiguration.
        var tcs = new TaskCompletionSource<CollectArticlesCommand>();
        var dispatcher = Substitute.For<IDispatcher>();
        dispatcher.SendAsync(Arg.Any<CollectArticlesCommand>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                tcs.TrySetResult(ci.Arg<CollectArticlesCommand>());
                return new CollectResult(0, 0);
            });

        var gate = Substitute.For<IBusReadyGate>();
        gate.IsReady.Returns(true);
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        var stopped = new TaskCompletionSource();
        lifetime.When(x => x.StopApplication()).Do(_ => stopped.TrySetResult());

        var worker = new CollectWorker(
            dispatcher, Substitute.For<IServiceScopeFactory>(), gate,
            Config(("Collector:MaxArticlesPerCycle", "3000"), ("Collector:MaxParallelSources", "2")),
            lifetime, NullLogger<CollectWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        var command = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        command.MaxArticles.Should().Be(3000);
        command.MaxParallelSources.Should().Be(2);
    }
}