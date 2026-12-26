using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetJournal.Shared;
using NetJournal.Shared.Infrastructure.Telemetry;

namespace NetJournal.Shared.Unit.Tests;

// The behavior is the only thing in the house that measures a dispatch, so its two promises are
// asserted directly: the duration and outcome reach telemetry, and a failure is still rethrown so
// the caller's own error handling never learns the cycle succeeded.
public class TimingBehaviorTests
{
    private sealed class CapturingTelemetry : ITelemetryRepository
    {
        public List<TelemetryEvent> Recorded { get; } = [];

        public Task RecordAsync(TelemetryEvent telemetry, CancellationToken ct = default)
        {
            Recorded.Add(telemetry);
            return Task.CompletedTask;
        }
    }

    private record WorkCommand : ICommand<string>;
    private record WorkQuery : IQuery<string>;

    [Fact]
    public async Task HandleAsync_ShouldRecordTheDurationOfASuccessfulCommand()
    {
        var telemetry = new CapturingTelemetry();
        var behavior = new TimingBehavior<WorkCommand, string>(telemetry);

        var result = await behavior.HandleAsync(new WorkCommand(), () => Task.FromResult("ok"), CancellationToken.None);

        result.Should().Be("ok");
        telemetry.Recorded.Should().ContainSingle(e =>
            e.Kind == "command" && e.Name == nameof(WorkCommand) && e.Success
            && e.DurationMs >= 0 && e.Error == null);
    }

    // A query is recorded too — the dashboard separates the two by Kind rather than by whether the
    // behavior happens to run.
    [Fact]
    public async Task HandleAsync_ShouldLabelAQueryAsSuch()
    {
        var telemetry = new CapturingTelemetry();
        var behavior = new TimingBehavior<WorkQuery, string>(telemetry);

        await behavior.HandleAsync(new WorkQuery(), () => Task.FromResult("ok"), CancellationToken.None);

        telemetry.Recorded.Should().ContainSingle(e => e.Kind == "query");
    }

    [Fact]
    public async Task HandleAsync_WhenTheHandlerThrows_ShouldRecordTheFailure_AndRethrow()
    {
        var telemetry = new CapturingTelemetry();
        var behavior = new TimingBehavior<WorkCommand, string>(telemetry);

        var act = () => behavior.HandleAsync(
            new WorkCommand(), () => throw new InvalidOperationException("handler exploded"), CancellationToken.None);

        // Rethrown: swallowing here would report a failed cycle as a successful one.
        await act.Should().ThrowAsync<InvalidOperationException>();
        telemetry.Recorded.Should().ContainSingle(e =>
            !e.Success && e.Error == nameof(InvalidOperationException) && e.DurationMs >= 0);
    }

    // A cancellation is a shutdown, not a failure — recording it would paint every deploy red.
    [Fact]
    public async Task HandleAsync_WhenCancelled_ShouldRecordNothing()
    {
        var telemetry = new CapturingTelemetry();
        var behavior = new TimingBehavior<WorkCommand, string>(telemetry);

        var act = () => behavior.HandleAsync(
            new WorkCommand(), () => throw new OperationCanceledException(), CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
        telemetry.Recorded.Should().BeEmpty();
    }

    // The Collector's reader factory takes ITelemetryRepository as a constructor argument, so a
    // service started WITHOUT an OpenSearch endpoint must still resolve it. Registering nothing
    // would make the whole service unbuildable at startup over a missing observability endpoint —
    // this test is the guard against that coming back.
    [Fact]
    public void AddTelemetry_WithoutAnEndpoint_ShouldStillResolveTheRepository()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTelemetry(openSearchUrl: null);
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<ITelemetryRepository>()
            .Should().BeOfType<DroppingTelemetryRepository>();
        // And the timing behavior is off, because there is nowhere to record into.
        provider.GetServices<IPipelineBehavior<WorkCommand, string>>().Should().BeEmpty();
    }

    [Fact]
    public void AddTelemetry_WithAnEndpoint_ShouldRegisterTheTimingBehavior()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTelemetry("http://localhost:9200");
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<ITelemetryRepository>()
            .Should().BeOfType<OpenSearchTelemetryRepository>();
        provider.GetServices<IPipelineBehavior<WorkCommand, string>>()
            .Should().ContainSingle().Which.Should().BeOfType<TimingBehavior<WorkCommand, string>>();
    }
}