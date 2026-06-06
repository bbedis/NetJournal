namespace NetJournal.Shared.Infrastructure.Messaging;

using System;
using System.Threading.Tasks;

public interface IMessageBus : IAsyncDisposable
{
    // Publication flexible avec Exchange et Routing Key
    Task PublishAsync<T>(string exchangeName, string routingKey, T message, CancellationToken cancellationToken) where T : notnull;

    // Abonnement avec topologie complète (Queue, Exchange, Clé de routage, et option DLX)
    Task SubscribeAsync<T>(
        string queueName,
        string exchangeName,
        string routingKey,
        Func<T, Task> onMessage,
        bool useRetryPattern = true) where T : notnull;
}
