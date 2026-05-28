using Dapper;
using FluentAssertions;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure;
using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Annotator.Infrastructure.Repositories;
using NetJournal.Collector.Infrastructure.Messaging;
using NetJournal.Collector.Infrastructure.Repositories;
using NetJournal.Shared;
using NSubstitute;
using Npgsql;
using RabbitMQ.Client;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace NetJournal.Annotator.Integration.Tests;

public class AnnotatorIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:15")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();
    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3-management")
        .Build();
    private string PostgresConnStr => _postgres.GetConnectionString();
    private string RabbitMqConnStr => _rabbitMq.GetConnectionString()!;

    private PostgresArticleRepository? _collectorRepo;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await _rabbitMq.StartAsync();

        Dapper.SqlMapper.AddTypeHandler(new NetJournal.Annotator.Infrastructure.Repositories.JsonbTypeHandler<NetJournal.Shared.Domain.Entities.EntityMetadata>());

        _collectorRepo = new PostgresArticleRepository(PostgresConnStr);

        using var conn = new NpgsqlConnection(PostgresConnStr);
        await conn.OpenAsync();

        const string sql =
            "CREATE TABLE IF NOT EXISTS articles (" +
            "id UUID PRIMARY KEY, title TEXT NOT NULL, content TEXT, " +
            "url TEXT UNIQUE NOT NULL, source_name TEXT, source_type TEXT, " +
            "published_at TIMESTAMP, collected_at TIMESTAMP DEFAULT NOW(), " +
            "status TEXT DEFAULT 'pending_annotation', metadata JSONB DEFAULT '{}', " +
            "created_at TIMESTAMP DEFAULT NOW(), updated_at TIMESTAMP, " +
            "url_hash TEXT UNIQUE);" +
            "CREATE INDEX IF NOT EXISTS idx_status ON articles(status);";

        await conn.ExecuteAsync(sql);
    }

    public async Task DisposeAsync()
    {
        await _postgres.StopAsync();
        await _rabbitMq.StopAsync();
    }

    [Fact]
    public async Task FullPipeline_ShouldAnnotate_Article()
    {
        // Arrange: insert article via Collector's repo
        var article = Article.New("LLM Test", "ACME Corp announced expansion in Paris, France on 2026-01-15.", "https://test.com", "Test", "rss", "pending_annotation");
        await _collectorRepo!.InsertUniqueAsync([article]);

        // Act: create handler with real Postgres + mock LLM
        var llm = Substitute.For<IOllamaClient>();
        llm.ExtractAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new EntityMetadata(
                companies: ["ACME Corp"],
                persons: [],
                countries: ["France"],
                cities: ["Paris"],
                events: ["Expansion"],
                eventDate: "2026-01-15",
                tags: ["business"]));

        await using var publisher = new RabbitMqPublisher(RabbitMqConnStr);
        await publisher.InitializeAsync();

        var handler = new AnnotateHandler(
            new AnnotatorPostgresRepository(PostgresConnStr),
            llm,
            publisher);

        var result = await handler.HandleAsync(new AnnotateCommand(article.Id), CancellationToken.None);

        // Assert
        result.ArticleId.Should().Be(article.Id);
        result.Metadata.Companies.Should().Contain("ACME Corp");
        result.Metadata.Countries.Should().Contain("France");
        result.Metadata.Cities.Should().Contain("Paris");
        result.Metadata.Events.Should().Contain("Expansion");
        result.Metadata.EventDate.Should().Be("2026-01-15");

        // Verify article in DB is updated
        var updated = await new PostgresArticleRepository(PostgresConnStr).GetByIdAsync(article.Id);
        updated!.Status.Should().Be("annotated");
        updated.Metadata.RootElement.EnumerateObject().First(p => p.Name.Equals("companies", System.StringComparison.OrdinalIgnoreCase)).Value.GetArrayLength().Should().BeGreaterThan(0);
    }
}
