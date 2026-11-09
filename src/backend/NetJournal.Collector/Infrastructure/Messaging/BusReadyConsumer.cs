using MassTransit;
using NetJournal.Collector.Application.Messaging;

namespace NetJournal.Collector.Infrastructure.Messaging;

// Flips the readiness gate when a probe round-trips through RabbitMQ. Registered on the
// collector's own bus, so a consumed probe proves the publish/consume connection is up.
public class BusReadyConsumer(
    IBusReadyGate gate,
    ILogger<BusReadyConsumer> logger)
    : IConsumer<BusReadyProbe>
{
    public Task Consume(ConsumeContext<BusReadyProbe> context)
    {
        logger.LogInformation("BusReadyProbe received — RabbitMQ publish/consume path is live");
        gate.Signal();
        return Task.CompletedTask;
    }
}
