using System.Text;
using RabbitMQ.Client;
using JsonSerializer = System.Text.Json.JsonSerializer;

using NetJournal.Shared.Infrastructure.Messaging;

namespace NetJournal.Collector.Infrastructure.Messaging;

public class RabbitMqPublisher(string connectionString) : IRabbitMqPublisher, IAsyncDisposable
{
    private IConnection? _connection;
    private IModel? _channel;
    private readonly string _exchange = "topic:netjournal.events";

    public Task InitializeAsync(CancellationToken ct = default)
    {
        var factory = new ConnectionFactory { Uri = new Uri(connectionString) };
        _connection = factory.CreateConnection();
        _channel = _connection!.CreateModel();
        _channel.ExchangeDeclare(_exchange, ExchangeType.Topic, durable: true);
        return Task.CompletedTask;
    }

    public async Task PublishAsync(string routingKey, object message, CancellationToken ct = default)
    {
        if (_channel == null)
            throw new InvalidOperationException("RabbitMQ publisher not initialized");

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));
        var props = _channel.CreateBasicProperties();
        props.DeliveryMode = 2; // Persistent
        props.ContentType = "application/json";

        _channel.BasicPublish(
            exchange: _exchange,
            routingKey: routingKey,
            mandatory: true,
            basicProperties: props,
            body: body);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_channel != null)
            {
                _channel.Close();
                _channel.Dispose();
                _channel = null;
            }
        }
        catch { /* best-effort */ }

        try
        {
            if (_connection != null)
            {
                _connection.Dispose();
                _connection = null;
            }
        }
        catch { /* best-effort */ }
    }
}
