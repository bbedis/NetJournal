namespace NetJournal.Collector.Infrastructure.Messaging;

public interface IRabbitMqPublisher : IAsyncDisposable
{
    Task PublishAsync(string routingKey, object message, CancellationToken ct = default);
}
