using MassTransit;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Messaging;
using NetJournal.Shared;

namespace NetJournal.Collector.Worker;

/// <remarks>
/// Neither ICommandHandler&lt;,&gt; nor IPublishEndpoint is injected directly: the handlers are
/// registered SCOPED (AddCQRS) and MassTransit registers IPublishEndpoint scoped too, while this
/// is a singleton hosted service. Both are captive dependencies that only DI scope validation
/// catches — and validation is ON in Development, so the worker was unbuildable there. That is
/// why the dev feed list never ran. IDispatcher is a singleton that opens its own scope per send
/// (the shape MarketCollectWorker uses); the probe publisher is resolved from a scope per tick.
///
/// Two cadences, one code path (same contract as <c>Retry:IntervalMinutes</c> and
/// <c>Market:RunMode</c>):
///   Collector:PollingIntervalMinutes unset/0 → ONE cycle, then stop the host so the process
///     exits with a code — the K8s CronJob contract. This is the DEFAULT: a CronJob that forgets
///     the env must not loop forever, so one-pass is what an unset value gives.
///   Collector:PollingIntervalMinutes &gt; 0 → repeat on that interval, for the dev compose where
///     there is no CronJob (compose sets it explicitly, so it keeps looping).
///
/// The per-source schedule is NOT here. Each source's own cadence lives in
/// <c>collector_source.cadence_minutes</c> and gates the fetch in ConditionalFetcher before any
/// HTTP, so this timer only decides how often the cycle wakes up. PollingIntervalHours is left to
/// the reader builders, which use it solely to cap a malformed Retry-After — see RssReaderBuilder
/// .ResolveMaxRetryAfter.
/// </remarks>
public class CollectWorker(
    IDispatcher dispatcher,
    IServiceScopeFactory scopes,
    IBusReadyGate busReady,
    IConfiguration config,
    IHostApplicationLifetime lifetime,
    ILogger<CollectWorker> logger)
    : BackgroundService
{
    // Bound the readiness wait so a slow broker can never hang the worker forever;
    // on timeout we proceed (fail-open) and log, rather than stall the pipeline.
    private static readonly TimeSpan BusReadyTimeout = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var intervalMinutes = config.GetValue<int>("Collector:PollingIntervalMinutes", 0);
        var maxArticles = config.GetValue<int>("Collector:MaxArticlesPerCycle", 2000);
        // Bounded parallel fan-out degree; a per-source cap is passed through unchanged.
        var maxParallel = config.GetValue<int>("Collector:MaxParallelSources", 2);
        var looping = intervalMinutes > 0;

        logger.LogInformation(
            "Collector worker started. Cadence: {Cadence}, MaxArticlesPerCycle: {Max} (per-source cap), MaxParallel: {P}",
            looping ? $"{intervalMinutes} min" : "one pass", maxArticles, maxParallel);

        await WaitForBusReady(ct);

        do
        {
            try
            {
                var result = await dispatcher.SendAsync(new CollectArticlesCommand(maxArticles, maxParallel), ct);
                logger.LogInformation(
                    "Collection complete: {Retrieved} retrieved, {New} new articles",
                    result.Retrieved, result.New);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A transient broker / DB / source hiccup must never kill the looping worker — log
                // and keep ticking. A one-pass (CronJob) run has no next tick, so it reports through
                // the exit code instead of exiting 0 on a failed cycle.
                logger.LogError(ex, "Error during article collection");
                if (!looping)
                {
                    Environment.ExitCode = 1;
                    break;
                }
            }

            if (!looping)
                break;

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
        while (!ct.IsCancellationRequested);

        logger.LogInformation("Collector worker stopping");

        // Only announce a stop when the cycle finished on its own. The looping path leaves this loop
        // solely because ct was cancelled, i.e. the host is already shutting down.
        if (!ct.IsCancellationRequested)
            lifetime.StopApplication();
    }

    // Poll-pub a probe until the consumer round-trips it (gate flips ready), so the first
    // real collection publishes into a live broker instead of a not-yet-connected one.
    // A dropped probe during the connect window is harmless: we re-pub each tick, and the
    // gate fires the moment the broker accepts. Bounded by BusReadyTimeout (fail-open).
    private async Task WaitForBusReady(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.Add(BusReadyTimeout);
        while (!busReady.IsReady && DateTime.UtcNow < deadline)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IPublishEndpoint>()
                    .Publish(new BusReadyProbe(), ct);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "BusReadyProbe publish failed; broker not ready yet");
            }

            await Task.Delay(250, ct);
        }

        if (busReady.IsReady)
            logger.LogInformation("Bus readiness confirmed — starting first collection cycle");
        else
            logger.LogWarning(
                "Bus readiness gate timed out after {Seconds}s — proceeding, early publishes may be lost",
                BusReadyTimeout.TotalSeconds);
    }
}
