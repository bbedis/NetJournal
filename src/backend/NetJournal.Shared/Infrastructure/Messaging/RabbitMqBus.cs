namespace NetJournal.Shared.Infrastructure.Messaging;

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

/// <summary>
/// RabbitMQ wrapper — single abstraction for publishing and consuming.
/// Implements the IMessageBus interface with topic exchange and optional retry DLX pattern.
/// Never reference RabbitMQ.Client directly in service code.
/// </summary>
public class RabbitMqBus : IMessageBus
{
    private readonly string _hostname;
    private IConnection? _connection;
    private IChannel? _channel;
    private bool _isDisposed;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);

    public RabbitMqBus(string hostname)
    {
        _hostname = hostname;
    }

    private async Task EnsureConnectedAsync()
    {
        if (_connection != null && _connection.IsOpen && _channel != null && _channel.IsOpen)
        {
            return;
        }

        await _connectionLock.WaitAsync();
        try
        {
            if (_connection != null && _connection.IsOpen && _channel != null && _channel.IsOpen)
            {
                return;
            }

            var factory = new ConnectionFactory
            {
                Uri = new Uri(_hostname),
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
            };

            int retryCount = 0;
            const int maxRetries = 5;

            while (retryCount < maxRetries)
            {
                try
                {
                    _connection = await factory.CreateConnectionAsync();
                    _channel = await _connection.CreateChannelAsync();
                    Console.WriteLine("[BUS] Connected to RabbitMQ.");
                    return;
                }
                catch (Exception ex) when (ex is BrokerUnreachableException || ex is SocketException || ex is IOException)
                {
                    retryCount++;
                    Console.WriteLine($"[BUS] Connection failed ({retryCount}/{maxRetries}). Retrying in 5s...");
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
            }

            throw new Exception("[BUS] Could not connect to RabbitMQ.");
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async Task PublishAsync<T>(string exchangeName, string routingKey, T message, CancellationToken cancellationToken = default) where T : notnull
    {
        await EnsureConnectedAsync();

        await _channel!.ExchangeDeclareAsync(exchange: exchangeName, type: ExchangeType.Topic, durable: true);

        var json = JsonSerializer.Serialize(message);
        var body = Encoding.UTF8.GetBytes(json);

        // CORRECT FOR V7+: Use BasicProperties directly
        var properties = new BasicProperties
        {
            Persistent = true
        };

        // CORRECT FOR V7+: Order of parameters is: exchange, routingKey, body, basicProperties
        await _channel.BasicPublishAsync(
            exchange: exchangeName,
            routingKey: routingKey,
            body: body,
            basicProperties: properties,
            mandatory: true
        );
    }

    public async Task SubscribeAsync<T>(
        string queueName,
        string exchangeName,
        string routingKey,
        Func<T, Task> onMessage,
        bool useRetryPattern = true)
        where T : notnull
    {
        await EnsureConnectedAsync();

        if (useRetryPattern)
        {
            string dlxExchange = $"{exchangeName}.dlx";
            string retryQueue = $"{queueName}.retry";
            string deadLetterQueue = $"{queueName}.error";

            await _channel!.ExchangeDeclareAsync(exchange: exchangeName, type: ExchangeType.Topic, durable: true);
            await _channel!.ExchangeDeclareAsync(exchange: dlxExchange, type: ExchangeType.Topic, durable: true);

            var queueArguments = new Dictionary<string, object?>
            {
                { "x-dead-letter-exchange", dlxExchange },
                { "x-dead-letter-routing-key", "retry" }
            };
            await _channel.QueueDeclareAsync(queue: queueName, durable: true, exclusive: false, autoDelete: false, arguments: queueArguments);
            await _channel.QueueBindAsync(queue: queueName, exchange: exchangeName, routingKey: routingKey);

            var retryArguments = new Dictionary<string, object?>
            {
                { "x-dead-letter-exchange", exchangeName },
                { "x-dead-letter-routing-key", routingKey },
                { "x-message-ttl", 10000 } 
            };
            await _channel.QueueDeclareAsync(queue: retryQueue, durable: true, exclusive: false, autoDelete: false, arguments: retryArguments);
            await _channel.QueueBindAsync(queue: retryQueue, exchange: dlxExchange, routingKey: "retry");

            await _channel.QueueDeclareAsync(queue: deadLetterQueue, durable: true, exclusive: false, autoDelete: false);
            await _channel.QueueBindAsync(queue: deadLetterQueue, exchange: dlxExchange, routingKey: "error");
        }
        else
        {
            await _channel!.ExchangeDeclareAsync(exchange: exchangeName, type: ExchangeType.Topic, durable: true);
            await _channel.QueueDeclareAsync(queue: queueName, durable: true, exclusive: false, autoDelete: false);
            await _channel.QueueBindAsync(queue: queueName, exchange: exchangeName, routingKey: routingKey);
        }

        var consumer = new AsyncEventingBasicConsumer(_channel);
        
        consumer.ReceivedAsync += async (model, ea) =>
        {
            try
            {
                var body = ea.Body.ToArray();
                var json = Encoding.UTF8.GetString(body);
                var message = JsonSerializer.Deserialize<T>(json);
                
                if (message != null)
                {
                    await onMessage(message);
                }

                await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[BUS] Error on {queueName}: {ex.Message}");

                long deathCount = GetDeathCount(ea.BasicProperties);

                if (useRetryPattern && deathCount < 3) 
                {
                    Console.WriteLine($"[BUS] Fail ({deathCount + 1}/3). Moving to retry queue.");
                    await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
                }
                else
                {
                    Console.WriteLine($"[BUS] Hard fail. Moving to error queue ({queueName}.error).");
                    
                    if (useRetryPattern)
                    {
                        // CORRECT FOR V7+: Create fresh BasicProperties for the publish operation
                        var errorProperties = new BasicProperties
                        {
                            Persistent = true
                        };

                        await _channel.BasicPublishAsync(
                            exchange: $"{exchangeName}.dlx",
                            routingKey: "error",
                            body: ea.Body,
                            basicProperties: errorProperties,
                            mandatory: true
                        );
                        
                        await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
                    }
                    else
                    {
                        await _channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false);
                    }
                }
            }
        };

        await _channel.BasicConsumeAsync(queue: queueName, autoAck: false, consumer: consumer);
    }

    private static long GetDeathCount(IReadOnlyBasicProperties properties)
    {
        if (properties.Headers != null && properties.Headers.TryGetValue("x-death", out var value) && value is List<object> list && list.Count > 0)
        {
            if (list[0] is Dictionary<string, object> deathProperties && deathProperties.TryGetValue("count", out var count))
            {
                return Convert.ToInt64(count);
            }
        }
        return 0;
    }

    public ValueTask DisposeAsync()
    {
        if (_isDisposed) return ValueTask.CompletedTask;
        _channel?.Dispose();
        _connection?.Dispose();
        _connectionLock.Dispose();
        _isDisposed = true;
        return ValueTask.CompletedTask;
    }
}