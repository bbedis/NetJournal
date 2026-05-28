using System.Text;
using System.Text.Json;
using NetJournal.Annotator.Application;
using NetJournal.Shared;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NetJournal.Annotator.Infrastructure.Messaging;

public class AnnotateConsumer(
    IDispatcher dispatcher,
    ILogger<AnnotateConsumer> logger,
    IConfiguration config)
    : IAsyncDisposable
{
    private IConnection? _connection;
    private IModel? _channel;
    private EventingBasicConsumer? _consumer;

    public async Task StartAsync(CancellationToken ct = default)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(config.GetConnectionString("RabbitMQ") ?? "amqp://guest:guest@localhost:5672/")
        };
        _connection = factory.CreateConnection();
        _channel = _connection!.CreateModel();
        _channel.ExchangeDeclare(Topology.Exchange, ExchangeType.Topic, durable: true);

        var queue = _channel.QueueDeclare("annotator.commands", durable: true, exclusive: false);
        _channel.QueueBind(queue.QueueName, Topology.Exchange, Topology.CollectorReady);

        _consumer = new EventingBasicConsumer(_channel);
        _consumer.Received += async (model, ea) =>
        {
            try
            {
                var body = ea.Body.ToArray();
                var articleId = JsonSerializer.Deserialize<Guid?>(Encoding.UTF8.GetString(body))
                    ?? throw new ArgumentException("Empty Guid");

                logger.LogInformation("Received annotate command for article {ArticleId}", articleId);

                await dispatcher.SendAsync(new AnnotateCommand(articleId), ct);

                _channel?.BasicAck(deliveryTag: ea.DeliveryTag, multiple: false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error processing annotate command");
                _channel?.BasicNack(deliveryTag: ea.DeliveryTag, multiple: false, requeue: false);
            }
        };

        _channel.BasicConsume(queue: queue.QueueName, autoAck: false, _consumer!);
        logger.LogInformation("Annotate consumer started on queue {Queue}", queue.QueueName);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _channel?.Close();
            _channel?.Dispose();
            _channel = null;
            _connection?.Dispose();
            _connection = null;
        }
        catch { /* best-effort */ }
    }
}
