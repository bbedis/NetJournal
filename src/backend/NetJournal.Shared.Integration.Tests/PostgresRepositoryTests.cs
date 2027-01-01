using Bogus;
using Dapper;
using FluentAssertions;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using Npgsql;
using System.Text.Json;
using Testcontainers.PostgreSql;

namespace NetJournal.Shared.Integration.Tests;

public class PostgresRepositoryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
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
            "url_hash TEXT UNIQUE, batch_id UUID);" +
            "CREATE INDEX IF NOT EXISTS idx_status ON articles(status);" +
            "CREATE INDEX IF NOT EXISTS idx_published ON articles(published_at DESC);" +
            "CREATE INDEX IF NOT EXISTS idx_metadata_gin ON articles USING GIN (metadata);" +
            "CREATE INDEX IF NOT EXISTS idx_url_hash ON articles USING btree (url_hash);" +
            "CREATE INDEX IF NOT EXISTS idx_articles_batch ON articles(batch_id, status);";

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
    public async Task CountBatchAsync_ShouldCountOnlySuccessesInTotal()
    {
        var batchId = Guid.NewGuid();
        var statuses = new[] { "indexed", "annotated", "indexed", "failed", "skipped", "pending_annotation" };

        using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        for (var i = 0; i < statuses.Length; i++)
        {
            var article = Article.New($"B{i}", "C", $"https://batch.com/{i}", "S", "rss");
            await _repo!.InsertUniqueAsync([article]);
            await conn.ExecuteAsync(
                "UPDATE articles SET status = @Status, batch_id = @Batch WHERE id = @Id",
                new { Status = statuses[i], Batch = batchId, Id = article.Id });
        }

        var counts = await _repo!.CountBatchAsync(batchId);

        // remaining = rows not finished yet; total = successes only (annotated + indexed) —
        // the failed and skipped rows complete the batch but are not announced.
        counts.Remaining.Should().Be(2);
        counts.Total.Should().Be(3);
    }

    [Fact]
    public async Task UpdateAsync_ShouldChangeStatus_And_Metadata()
    {
        var article = Article.New("Update Me", "C", "https://update.com", "S", "rss");
        await _repo!.InsertUniqueAsync([article]);

        var retrieved = await _repo.GetByIdAsync(article.Id);
        retrieved.Should().NotBeNull();
        retrieved = retrieved! with { Status = "annotated", Metadata = JsonDocument.Parse("{\"companies\": [\"ACME\"]}") };
        await _repo.UpdateAsync(retrieved);

        var updated = await _repo.GetByIdAsync(article.Id);
        updated!.Status.Should().Be("annotated");
    }

    // The market news context: a headline whose title OR whose annotation tag matches the term,
    // narrowed to a publication window. Two things this pins down that a unit test cannot:
    // that the AND (window) does not swallow the OR (title/tag), and that the tag leg reads the
    // PascalCase key AnnotateHandler actually serializes — a casing slip finds nothing silently.
    [Fact]
    public async Task SearchByTitleAsync_MatchesTitleOrTag_InsideTheWindow()
    {
        var window = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        var tagged = Article.New("Marché des énergies", "C", "https://s.test/tag", "S", "rss",
            publishedAt: new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc));
        await _repo!.InsertUniqueAsync(
        [
            Article.New("Gold reaches a record", "C", "https://s.test/title", "S", "rss",
                publishedAt: new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc)),
            Article.New("Gold outside the window", "C", "https://s.test/old", "S", "rss",
                publishedAt: new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)),
            tagged
        ]);

        var stored = await _repo.GetByIdAsync(tagged.Id);
        await _repo.UpdateAsync(stored! with { Metadata = JsonDocument.Parse("{\"Tags\": [\"Gold\"]}") });

        var inside = await _repo.SearchByTitleAsync("gold", 10, CancellationToken.None, window);

        inside.Select(a => a.Url).Should().BeEquivalentTo(["https://s.test/title", "https://s.test/tag"]);

        // No window: the stale row comes back too. Without the parentheses the window would have
        // bound tighter than the OR and this would drop to 2.
        (await _repo.SearchByTitleAsync("gold", 10)).Should().HaveCount(3);
    }
}
