using Dapper;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using Npgsql;
using System.Text.Json;

namespace NetJournal.Market.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="IMarketArticleRepository"/>. Npgsql confined here
/// (rule I1). UNIQUE(topic_key, language) makes regeneration idempotent — one row per topic
/// per language.
/// </summary>
public sealed class PostgresMarketArticleRepository(string connectionString) : IMarketArticleRepository
{
    static PostgresMarketArticleRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    private sealed class ArticleRow
    {
        public Guid Id { get; set; }
        public string TopicKey { get; set; } = "";
        public string Language { get; set; } = "";
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public string Status { get; set; } = "";
        public string Model { get; set; } = "";
        public string Instruments { get; set; } = "[]";
        public string NewsRefs { get; set; } = "[]";
        public DateTime? PublishedAt { get; set; }
        public DateTime? RegeneratingAt { get; set; }
    }

    public async Task InsertAsync(MarketArticle article, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(article);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            INSERT INTO market_article (id, topic_key, language, title, body, status, model,
                instruments, news_refs)
            VALUES (@Id, @TopicKey, @Language, @Title, @Body, @Status, @Model,
                CAST(@Instruments AS jsonb), CAST(@NewsRefs AS jsonb))";

        await conn.ExecuteAsync(sql, article).ConfigureAwait(false);
    }

    public async Task<MarketArticle?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(
            "SELECT * FROM market_article WHERE id = @Id", new { Id = id }).ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<IEnumerable<MarketArticle>> GetByTopicAsync(string topicKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(topicKey);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_article
            WHERE topic_key = @TopicKey
            ORDER BY language";

        var rows = await conn.QueryAsync<ArticleRow>(sql, new { TopicKey = topicKey }).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<IEnumerable<MarketArticle>> GetAllAsync(CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            SELECT * FROM market_article
            ORDER BY generated_at DESC";

        var rows = await conn.QueryAsync<ArticleRow>(sql).ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task SetStatusAsync(Guid id, string status, DateTime? publishedAtUtc, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET status = @Status, published_at = @PublishedAt
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new { Id = id, Status = status, PublishedAt = publishedAtUtc }).ConfigureAwait(false);
    }

    public async Task SetContentAsync(Guid id, string title, string body, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET title = @Title, body = @Body
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new { Id = id, Title = title, Body = body }).ConfigureAwait(false);
    }

    private static MarketArticle MapFrom(ArticleRow row)
    {
        // Validate the stored JSON before mapping so a corrupt row fails loudly here instead of
        // surfacing later when the handler re-serialises it.
        using var instruments = JsonDocument.Parse(row.Instruments);
        using var newsRefs = JsonDocument.Parse(row.NewsRefs);

        return new MarketArticle(
            row.Id, row.TopicKey, row.Language, row.Title, row.Body, row.Status, row.Model,
            row.Instruments, row.NewsRefs, row.PublishedAt, row.RegeneratingAt);
    }

    public async Task SetRegeneratingAsync(Guid id, DateTime? startedAtUtc, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET regenerating_at = @StartedAtUtc
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new { Id = id, StartedAtUtc = startedAtUtc }).ConfigureAwait(false);
    }

    public async Task SetRegeneratedAsync(
        Guid id, string title, string body, string model,
        string instruments, string newsRefs, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE market_article
            SET title = @Title,
                body = @Body,
                model = @Model,
                instruments = CAST(@Instruments AS jsonb),
                news_refs = CAST(@NewsRefs AS jsonb),
                generated_at = now(),
                regenerating_at = NULL
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new
        {
            Id = id, Title = title, Body = body, Model = model,
            Instruments = instruments, NewsRefs = newsRefs
        }).ConfigureAwait(false);
    }
}