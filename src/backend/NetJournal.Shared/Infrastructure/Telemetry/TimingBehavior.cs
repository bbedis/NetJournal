using System.Diagnostics;
using NetJournal.Shared.Infrastructure.Telemetry;

namespace NetJournal.Shared.Infrastructure.Telemetry;

/// <summary>
/// Measures how long one dispatched command or query took and records the outcome, success or
/// failure, on the pipeline seam the Dispatcher already walks. This is the whole reason the seam
/// exists: Annotator, Collector, Market and Search all dispatch through <c>IDispatcher</c>, so one
/// behavior here yields the collection and annotation timings without a change in any handler.
///
/// Registered innermost (after LoggingBehavior and ValidationBehavior) so the number is the HANDLER's
/// duration, not the logging and validation tax around it.
/// </summary>
public class TimingBehavior<TRequest, TResponse>(ITelemetryRepository telemetry)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    // Computed once per closed generic type, not per call: a behavior instance is resolved per
    // dispatch, but this field belongs to the generic type and so is evaluated a single time.
    private static readonly string s_kind =
        typeof(TRequest).GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>))
            ? "query"
            : "command";

    public async Task<TResponse> HandleAsync(TRequest request, Func<Task<TResponse>> next, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await next();
            await RecordAsync(started, succeeded: true, error: null);
            return response;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Recorded and then RETHROWN. Swallowing here would turn a failed cycle into a
            // successful one; the caller's own error handling must still see it.
            await RecordAsync(started, succeeded: false, error: ex.GetType().Name);
            throw;
        }
    }

    // A cancellation is a shutdown, not a failure: recording it would paint every deploy as an
    // error in the dashboard. Nothing is written for it.
    private async Task RecordAsync(long started, bool succeeded, string? error)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        await telemetry.RecordAsync(new TelemetryEvent(
            Kind: s_kind,
            Name: typeof(TRequest).Name,
            DurationMs: (long)elapsed.TotalMilliseconds,
            Success: succeeded,
            Error: error));
    }
}