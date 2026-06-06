using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.Messaging;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Shared.Infrastructure.Messaging;
using NSubstitute;
using Npgsql;
using OpenSearch.Client;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;

namespace NetJournal.Search.Integration.Tests;

public class IndexerIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:15")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder()
        .WithImage("rabbitmq:3-management")
        .Build();

    private string PostgresConnStr => _postgres.GetConnectionString();
    private string RabbitMqConnStr => _rabbitMq.GetConnectionString()!;

    private PostgresArticleRepository? _articleRepo;
    private IContainer? _opensearch;
    private OpenSearchClient? _osClient;
    private string _osIndexName = string.Empty;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await _rabbitMq.StartAsync();

        _opensearch = new ContainerBuilder()
            .WithImage("opensearchproject/opensearch:2")
            .WithEnvironment("discovery.type", "single-node")
            .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true")
            .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
            .WithPortBinding(9200, 9200)
            .WithWaitStrategy(
                Wait.ForUnixContainer()
                    .UntilHttpRequestIsSucceeded(request =>
                        request.ForPort(9200)))
            .Build();
        await _opensearch.StartAsync();

        var uri = new Uri(
            $"http://{_opensearch.Hostname}:{_opensearch.GetMappedPublicPort(9200)}");
        var settings = new ConnectionSettings(uri);
        _osClient = new OpenSearchClient(settings);

        _osIndexName = $"netjournal-articles-{Guid.NewGuid():N}";

        _articleRepo = new PostgresArticleRepository(PostgresConnStr);

        using var conn = new NpgsqlConnection(PostgresConnStr);
        await conn.OpenAsync();
        await conn.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS articles (
                id UUID PRIMARY KEY, title TEXT NOT NULL, content TEXT,
                url TEXT UNIQUE NOT NULL, source_name TEXT, source_type TEXT,
                published_at TIMESTAMP, collected_at TIMESTAMP DEFAULT NOW(),
                status TEXT DEFAULT 'pending_annotation', metadata JSONB DEFAULT '{}',
                created_at TIMESTAMP DEFAULT NOW(), updated_at TIMESTAMP,
                url_hash TEXT UNIQUE);
            CREATE INDEX IF NOT EXISTS idx_status ON articles(status);
            """);

        // Create index — let OpenSearch auto-detect field types from SearchDocument POCOs
        await _osClient!.Indices.CreateAsync(_osIndexName);
    }

    public async Task DisposeAsync()
    {
        if (_osClient != null && !string.IsNullOrEmpty(_osIndexName))
        {
            var existsResponse = await _osClient.Indices.ExistsAsync(_osIndexName);
            if (existsResponse.Exists)
                await _osClient.Indices.DeleteAsync(_osIndexName);
        }
        if (_opensearch != null) await _opensearch.StopAsync();
        await _rabbitMq.StopAsync();
        await _postgres.StopAsync();
    }

    [Fact]
    public async Task RabbitMqBus_ShouldConnect_AndPublish_ToTopicExchange()
    {
        // Arrange: start RabbitMQ container and set up a consumer queue
        await _rabbitMq.StartAsync();
        var rabbitConnStr = _rabbitMq.GetConnectionString()!;

        // Declare a test queue bound to the same exchange with matching routing key
        var rawFactory = new ConnectionFactory { Uri = new Uri(rabbitConnStr) };
        await using var rawConn = await rawFactory.CreateConnectionAsync();
        await using var rawChannel = await rawConn.CreateChannelAsync();
        await rawChannel.ExchangeDeclareAsync(Topology.Exchange, RabbitMQ.Client.ExchangeType.Topic, durable: true);
        var testQueue = $"test.publisher.queue.{Guid.NewGuid():N}";
        await rawChannel.QueueDeclareAsync(testQueue, durable: false, exclusive: true);
        await rawChannel.QueueBindAsync(testQueue, Topology.Exchange, Topology.CollectorReady);

        // Act: publish via RabbitMqBus, then consume with raw client
        await using var bus = new RabbitMqBus(rabbitConnStr);

        var testArticleId = Guid.NewGuid();
        await bus.PublishAsync(Topology.Exchange, Topology.CollectorReady, testArticleId);

        var result = await rawChannel.BasicGetAsync(testQueue, autoAck: true);
        result.Should().NotBeNull("Message should be routed to bound queue");

        var receivedId = System.Text.Json.JsonSerializer.Deserialize<Guid>(
            System.Text.Encoding.UTF8.GetString(result!.Body.ToArray()));
        receivedId.Should().Be(testArticleId);

        await bus.DisposeAsync();
    }

    [Fact]
    public async Task RabbitMqBus_ShouldNotCrash_OnUnroutableMessage()
    {
        // Arrange: bus connected, NO queue bound to the routing key
        await _rabbitMq.StartAsync();
        var rabbitConnStr = _rabbitMq.GetConnectionString()!;

        await using var bus = new RabbitMqBus(rabbitConnStr);

        // Act: publish with a routing key that has no bound queue
        // With mandatory:true and no binding, RabbitMQ returns the message.
        // The bus should handle this gracefully without crashing.
        await bus.PublishAsync("no.such.exchange", "no.such.key", new { test = true });
    }

    [Fact]
    public async Task SearchQuery_ShouldReturnFacets_FromOpenSearch()
    {
        // Arrange: index a known document directly
        var article = Article.New(
            "OpenSearch Search Performance Guide",
            "TechCorp and DataInc published findings about search performance in Berlin, Germany.",
            "https://test-search.com/article/2",
            "TechBlog", "rss", "annotated");

        var doc = new SearchDocument
        {
            Id = article.Id,
            Title = article.Title,
            Content = article.Content,
            Url = article.Url,
            SourceName = article.SourceName,
            SourceType = article.SourceType,
            PublishedAt = article.PublishedAt,
            CollectedAt = article.CollectedAt,
            Status = article.Status,
            Companies = ["TechCorp", "DataInc"],
            Persons = ["Jane Smith"],
            Countries = ["Germany"],
            Cities = ["Berlin"],
            Events = ["Performance"],
            Tags = ["search", "performance"],
            EventDate = null,
            CreatedAt = DateTime.UtcNow
        };

        // Index via high-level client (no explicit refresh needed — auto-refresh ~1s in testcontainers)
        await _osClient!.IndexAsync(doc, i => i
            .Index(_osIndexName)
            .Id(article.Id.ToString()));

        // Give auto-refresh time to pick up the document
        await Task.Delay(1500);

        // Act: search via handler
        var handler = new SearchQueryHandler(new SearchRepository(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OpenSearch:IndexName"] = _osIndexName
            })
            .Build()));

        var result = await handler.HandleAsync(new ArticleSearchQuery(
            Query: "search",
            Companies: ["TechCorp"],
            Persons: null,
            Countries: null,
            Cities: null,
            Events: null,
            Tags: null,
            FromDate: null,
            ToDate: null,
            Page: 1, PageSize: 20), CancellationToken.None);

        // Assert
        result.Hits.Should().HaveCount(1);
        result.Total.Should().Be(1);
        result.Facets.Companies.Should().Contain("TechCorp");
        result.Facets.Companies.Should().Contain("DataInc");
        result.Facets.Persons.Should().Contain("Jane Smith");
        result.Facets.Tags.Should().Contain("search");
        result.Facets.Tags.Should().Contain("performance");
    }
}
