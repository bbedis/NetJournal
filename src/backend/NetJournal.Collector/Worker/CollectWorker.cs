using MassTransit;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Messaging;
using NetJournal.Shared;

namespace NetJournal.Collector.Worker;

// Neither ICommandHandler<,> nor IPublishEndpoint is injected directly: the handlers are
// registered SCOPED (AddCQRS) and MassTransit registers IPublishEndpoint scoped too, while this
// is a singleton hosted service. Both are captive dependencies that only DI scope validation
// catches — and validation is ON in Development, so the worker was unbuildable there. That is
// why the dev feed list never ran. IDispatcher is a singleton that opens its own scope per send
// (the shape MarketCollectWorker uses); the probe publisher is resolved from a scope per tick.
public class CollectWorker(
    IDispatcher dispatcher,
    IServiceScopeFactory scopes,
    IBusReadyGate busReady,
    IConfiguration config,
    ILogger<CollectWorker> logger)
    : BackgroundService
{
    // Bound the readiness wait so a slow broker can never hang the worker forever;
    // on timeout we proceed (fail-open) and log, rather than stall the pipeline.
    private static readonly TimeSpan BusReadyTimeout = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var intervalHours = config.GetValue<int>("Collector:PollingIntervalHours", 6);
        var intervalMinutes = config.GetValue<int>("Collector:PollingIntervalMinutes", 0);
        var maxArticles = config.GetValue<int>("Collector:MaxArticlesPerCycle", 2000);
        // Bounded parallel fan-out degree; a per-source cap is passed through unchanged.
        var maxParallel = config.GetValue<int>("Collector:MaxParallelSources", 2);
        var interval = ResolveInterval(intervalMinutes, intervalHours);

        logger.LogInformation(
            "Collector worker started. Interval: {IntervalMinutes} min, MaxArticlesPerCycle: {Max} (per-source cap), MaxParallel: {P}",
            interval.TotalMinutes, maxArticles, maxParallel);

        await WaitForBusReady(ct);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await dispatcher.SendAsync(new CollectArticlesCommand(maxArticles, maxParallel), ct);
                logger.LogInformation(
                    "Collection complete: {Retrieved} retrieved, {New} new articles",
                    result.Retrieved, result.New);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error during article collection");
            }

            await Task.Delay(interval, ct);
        }

        logger.LogInformation("Collector worker stopping");
    }

    // Inter-cycle delay resolution. PollingIntervalMinutes takes precedence over the
    // legacy PollingIntervalHours so a sub-hour cadence (the 10-minute E2E schedule)
    // can be expressed exactly: a fractional hour would not survive GetValue<int>
    // ("0.16" → 0) and turn the loop into a no-delay hot spin. When minutes is unset
    // (0) the hours value is used, so production (6h) is unchanged.
    internal static TimeSpan ResolveInterval(int pollingIntervalMinutes, int pollingIntervalHours)
        => pollingIntervalMinutes > 0
            ? TimeSpan.FromMinutes(pollingIntervalMinutes)
            : TimeSpan.FromHours(pollingIntervalHours);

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
