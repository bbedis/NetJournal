using Dapper;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using Npgsql;
using System.Text.Json;

namespace NetJournal.Shared.Infrastructure.Repositories;

public class PostgresArticleRepository(string connectionString) : IArticleRepository
{
    private const string InsertUniqueSql = @"
        INSERT INTO articles (id, title, content, url, source_name, source_type,
            published_at, collected_at, status, metadata, created_at, updated_at, url_hash)
        VALUES (@Id, @Title, @Content, @Url, @SourceName, @SourceType,
            @PublishedAt, @CollectedAt, @Status, CAST(@Metadata AS jsonb), @CreatedAt, @UpdatedAt, @UrlHash)
        ON CONFLICT (url_hash) DO NOTHING
        RETURNING id, title, content, url, source_name, source_type,
            published_at, collected_at, status, metadata, created_at, updated_at";

    private class ArticleRow
    {
        public Guid id { get; set; }
        public string title { get; set; } = "";
        public string? content { get; set; }
        public string url { get; set; } = "";
        public string? source_name { get; set; }
        public string? source_type { get; set; }
        public DateTime? published_at { get; set; }
        public DateTime collected_at { get; set; }
        public string status { get; set; } = "";
        public string? metadata { get; set; }
        public DateTime created_at { get; set; }
        public DateTime updated_at { get; set; }
        public string? url_hash { get; set; }
    }

    public async Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(articles);

        var articleList = articles.ToList();
        if (!articleList.Any())
            return [];

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        using var trans = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            var newArticles = new List<Article>();

            foreach (var article in articleList)
            {
                var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(
                    InsertUniqueSql,
                    new
                    {
                        article.Id,
                        article.Title,
                        article.Content,
                        article.Url,
                        article.SourceName,
                        article.SourceType,
                        PublishedAt = article.PublishedAt?.ToUniversalTime(),
                        article.CollectedAt,
                        article.Status,
                        Metadata = article.Metadata.RootElement.GetRawText(),
                        article.CreatedAt,
                        article.UpdatedAt,
                        article.UrlHash
                    },
                    trans).ConfigureAwait(false);

                if (row is not null)
                    newArticles.Add(MapFrom(row));
            }

            await trans.CommitAsync(ct).ConfigureAwait(false);
            return newArticles;
        }
        catch
        {
            await trans.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<Article?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = "SELECT * FROM articles WHERE id = @Id";
        var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(sql, new { Id = id })
            .ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = "SELECT * FROM articles WHERE url = @Url";
        var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(sql, new { Url = url })
            .ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task UpdateAsync(Article article, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(article);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE articles
            SET status = @Status,
                metadata = CAST(@Metadata AS jsonb),
                updated_at = @UpdatedAt
            WHERE id = @Id";

        await conn.ExecuteAsync(sql, new
        {
            Id = article.Id,
            Status = article.Status,
            Metadata = article.Metadata.RootElement.GetRawText(),
            UpdatedAt = DateTime.UtcNow
        }).ConfigureAwait(false);
    }

    private static Article MapFrom(ArticleRow row)
    {
        return new Article(
            Id: row.id,
            Title: row.title,
            Content: row.content ?? "",
            Url: row.url,
            SourceName: row.source_name ?? "",
            SourceType: row.source_type ?? "",
            PublishedAt: row.published_at,
            CollectedAt: row.collected_at,
            Status: row.status,
            Metadata: JsonDocument.Parse(row.metadata ?? "{}"),
            CreatedAt: row.created_at,
            UpdatedAt: row.updated_at);
    }
}
