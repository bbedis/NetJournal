using System.Text.Json;
using Dapper;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Search.Application;
using NetJournal.Shared.Application;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using Npgsql;
using OpenSearch.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;

namespace NetJournal.Search.Integration.Tests;

public class IndexerIntegrationTests : IAsyncLifetime
{
    // postgres:17 — the version k8s/10-postgres.yaml, every e2e stack and the other four
    // integration suites use. It was 15 here alone, so this suite tested a database no
    // environment actually runs.
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-management")
        .Build();

    private string PostgresConnStr => _postgres.GetConnectionString();
    private string RabbitMqConnStr => _rabbitMq.GetConnectionString()!;

    private PostgresArticleRepository? _articleRepo;
    private IContainer? _opensearch;
    private OpenSearchClient? _osClient;
    private string _osUrl = string.Empty;
    private string _osIndexName = string.Empty;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await _rabbitMq.StartAsync();

        // Default to a random free host port (0 => Testcontainers picks one) so the test never
        // collides with a locally-running OpenSearch on 9200 ("Bind for 0.0.0.0:9200 failed:
        // port is already allocated"). CI also gets a free ephemeral port. Override with
        // TEST_OPENSEARCH_HOST_PORT to pin a specific port. The client URL below resolves the
        // actual mapped port via GetMappedPublicPort, so a random host port is transparent.
        int osHostPort =
            int.TryParse(Environment.GetEnvironmentVariable("TEST_OPENSEARCH_HOST_PORT"), out var p)
                ? p : 0;

        _opensearch = new ContainerBuilder("opensearchproject/opensearch:2.17.0")
            .WithEnvironment("discovery.type", "single-node")
            .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true")
            .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
            .WithPortBinding(osHostPort, 9200)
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
        _osUrl = uri.ToString();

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
                url_hash TEXT UNIQUE, batch_id UUID);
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
            Metadata = new SearchMetadata
            {
                Companies = ["TechCorp", "DataInc"],
                Persons = ["Jane Smith"],
                Countries = ["Germany"],
                Cities = ["Berlin"],
                Events = ["Performance"],
                Tags = ["search", "performance"],
                EventDate = null
            },
            CreatedAt = DateTime.UtcNow
        };

        // Index via high-level client (no explicit refresh needed — auto-refresh ~1s in testcontainers)
        await _osClient!.IndexAsync(doc, i => i
            .Index(_osIndexName)
            .Id(article.Id.ToString()));

        // Give auto-refresh time to pick up the document
        await Task.Delay(1500);

        // Act: search via handler — point it at the SAME OpenSearch the doc was indexed into
        // (the Testcontainers instance), not the default localhost:9200 dev endpoint.
        var options = Microsoft.Extensions.Options.Options.Create(new SearchOptions { IndexName = _osIndexName });
        var handler = new SearchQueryHandler(new SearchRepository(options, _osUrl));

        var result = await handler.HandleAsync(new ArticleSearchQuery(
            Query: "search",
            Companies: ["TechCorp"],
            Persons: null,
            Countries: null,
            Cities: null,
            Events: null,
            Tags: null,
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

    // Regression for the empty-facets bug. AnnotateHandler stores metadata in Postgres as the raw
    // System.Text.Json default serialisation of EntityMetadata => PascalCase keys
    // (Companies/Persons/Countries/…). IndexAsync used to read lowercase keys and
    // JsonElement.TryGetProperty is case-sensitive, so every lookup missed and every facet was
    // indexed empty => the search/aggregation returned 0 buckets. This feeds the exact PascalCase
    // JSON the pipeline writes through the real IndexAsync and asserts the facet survives.
    [Fact]
    public async Task IndexAsync_ShouldPopulateFacets_FromPascalCaseDbMetadata()
    {
        var metadata = JsonDocument.Parse(JsonSerializer.Serialize(new EntityMetadata(
            companies: ["Iran", "Hormuz Shipping"],
            persons: ["Donald J. Trump"],
            countries: ["US", "IR"],
            events: ["Attaques dans le détroit d'Hormuz"],
            tags: ["oil", "Iran"])));

        var article = new Article(
            Id: Guid.NewGuid(),
            Title: "Oil falls as Trump signals restraint on Iran",
            Content: "Oil prices fell as Trump signaled restraint on Iran amid fresh Hormuz shipping attacks.",
            Url: "https://reuters.test/hormuz",
            SourceName: "Reuters",
            SourceType: "api",
            // Not null on purpose: SearchAsync sorts by publishedAt when there is no text
            // query, and an index whose only doc lacks the field has no mapping for it —
            // the sort request then errors and the search comes back empty.
            PublishedAt: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            CollectedAt: DateTime.UtcNow,
            Status: "annotated",
            Metadata: metadata,
            CreatedAt: DateTime.UtcNow,
            UpdatedAt: DateTime.UtcNow);

        var options = Microsoft.Extensions.Options.Options.Create(new SearchOptions { IndexName = _osIndexName });
        var repo = new SearchRepository(options, _osUrl);

        await repo.IndexAsync(article, CancellationToken.None);
        await Task.Delay(1500); // auto-refresh

        var result = await new SearchQueryHandler(repo).HandleAsync(new ArticleSearchQuery(
            Query: null,
            Companies: ["Iran"],
            Persons: null,
            Countries: null,
            Cities: null,
            Events: null,
            Tags: null,
            Page: 1, PageSize: 20), CancellationToken.None);

        result.Hits.Should().HaveCount(1);
        result.Facets.Companies.Should().Contain("Iran").And.Contain("Hormuz Shipping");
        result.Facets.Persons.Should().Contain("Donald J. Trump");
        result.Facets.Countries.Should().Contain("US").And.Contain("IR");
        result.Facets.Tags.Should().Contain("oil");
    }
}