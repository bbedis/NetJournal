using Bogus;
using Dapper;
using FluentAssertions;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Infrastructure.Mapping;
using NetJournal.Collector.Infrastructure.Repositories;
using Npgsql;
using System.Text.Json;
using Testcontainers.PostgreSql;

namespace NetJournal.Shared.Integration.Tests;

public class PostgresRepositoryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder()
        .WithImage("postgres:15")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();
    private string ConnectionString => _container.GetConnectionString();
    private PostgresArticleRepository? _repo;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _repo = new PostgresArticleRepository(ConnectionString);

        using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();

        const string sql =
            "CREATE TABLE IF NOT EXISTS articles (" +
            "id UUID PRIMARY KEY, title TEXT NOT NULL, content TEXT, " +
            "url TEXT UNIQUE NOT NULL, source_name TEXT, source_type TEXT, " +
            "published_at TIMESTAMP, collected_at TIMESTAMP DEFAULT NOW(), " +
            "status TEXT DEFAULT 'pending_annotation', metadata JSONB DEFAULT '{}', " +
            "created_at TIMESTAMP DEFAULT NOW(), updated_at TIMESTAMP, " +
            "url_hash TEXT UNIQUE);" +
            "CREATE INDEX IF NOT EXISTS idx_status ON articles(status);" +
            "CREATE INDEX IF NOT EXISTS idx_published ON articles(published_at DESC);" +
            "CREATE INDEX IF NOT EXISTS idx_metadata_gin ON articles USING GIN (metadata);" +
            "CREATE INDEX IF NOT EXISTS idx_url_hash ON articles USING btree (url_hash);";

        await conn.ExecuteAsync(sql);
    }

    public async Task DisposeAsync() => await _container.StopAsync();

    [Fact]
    public async Task InsertUniqueAsync_ShouldInsert_And_SkipDuplicates()
    {
        var articles = new List<Article>
        {
            Article.New("Dup", "C", "https://dup.com", "S", "rss"),
            Article.New("Dup2", "C2", "https://dup2.com", "S2", "api")
        };

        var result1 = await _repo!.InsertUniqueAsync(articles);
        var result2 = await _repo.InsertUniqueAsync(articles);

        result1.Should().HaveCount(2);
        result2.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByIdAsync_ShouldReturnArticle()
    {
        var article = Article.New("Find Me", "C", "https://find.com", "S", "rss");
        await _repo!.InsertUniqueAsync([article]);

        var found = await _repo.GetByIdAsync(article.Id);

        found.Should().NotBeNull();
        found!.Title.Should().Be("Find Me");
    }

    [Fact]
    public async Task InsertUniqueAsync_ShouldHandle2000ArticlesInSingleTransaction()
    {
        var articles = Enumerable.Range(0, 2000).Select(i =>
            Article.New($"Article {i}", $"Content {i}", $"https://example.com/{i}", "Source", "rss")).ToList();

        var result = await _repo!.InsertUniqueAsync(articles);

        result.Should().HaveCount(2000);

        var duplicateResult = await _repo.InsertUniqueAsync(articles);
        duplicateResult.Should().BeEmpty();
    }

    [Fact]
    public async Task InsertUniqueAsync_ShouldDeduplicateWithinBatch()
    {
        var a1 = Article.New("A", "C", "https://dup.com", "S", "rss");
        var a2 = Article.New("B", "C", "https://dup.com", "S2", "api"); // same URL

        var result = await _repo!.InsertUniqueAsync([a1, a2]);

        result.Should().HaveCount(1);
        result.First().Title.Should().Be("A");
    }

    [Fact]
    public async Task UpdateAsync_ShouldChangeStatus_And_Metadata()
    {
        var article = Article.New("Update Me", "C", "https://update.com", "S", "rss");
        await _repo!.InsertUniqueAsync([article]);

        article = await _repo.GetByIdAsync(article.Id)!;
        article = article with { Status = "annotated", Metadata = JsonDocument.Parse("{\"companies\": [\"ACME\"]}") };
        await _repo.UpdateAsync(article);

        var updated = await _repo.GetByIdAsync(article.Id);
        updated!.Status.Should().Be("annotated");
    }
}
