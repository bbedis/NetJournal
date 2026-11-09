namespace NetJournal.Collector.Application.Messaging;

// Sentinel published to prove the MassTransit -> RabbitMQ publish/consume path is live
// before the first collection cycle. A round-trip of this message (published by the
// worker, consumed by BusReadyConsumer) is a decoupled, transport-level liveness signal:
// if it can be delivered, real ArticleCollected publishes will be too.
public record BusReadyProbe();
