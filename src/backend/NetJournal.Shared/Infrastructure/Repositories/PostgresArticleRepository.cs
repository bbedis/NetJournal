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
                var row = await conn.QueryFirstOrDefaultAsync<dynamic>(
                    InsertUniqueSql,
                    new
                    {
                        Id = article.Id,
                        Title = article.Title,
                        Content = (object?)article.Content ?? DBNull.Value,
                        Url = article.Url,
                        SourceName = article.SourceName,
                        SourceType = article.SourceType,
                        PublishedAt = (object?)article.PublishedAt?.ToUniversalTime() ?? DBNull.Value,
                        CollectedAt = article.CollectedAt,
                        Status = article.Status,
                        Metadata = (object)article.Metadata.RootElement.GetRawText(),
                        CreatedAt = article.CreatedAt,
                        UpdatedAt = article.UpdatedAt,
                        UrlHash = article.UrlHash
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
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(sql, new { Id = id })
            .ConfigureAwait(false);

        return row is null ? null : MapFrom(row);
    }

    public async Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = "SELECT * FROM articles WHERE url = @Url";
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(sql, new { Url = url })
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

    private static Article MapFrom(dynamic row)
    {
        return new Article(
            Id: Guid.Parse(row.id.ToString()),
            Title: row.title?.ToString() ?? "",
            Content: row.content?.ToString() ?? "",
            Url: row.url?.ToString() ?? "",
            SourceName: row.source_name?.ToString() ?? "",
            SourceType: row.source_type?.ToString() ?? "",
            PublishedAt: TryParseDateTime(row.published_at),
            CollectedAt: DateTime.Parse(row.collected_at.ToString()),
            Status: row.status?.ToString() ?? "pending_annotation",
            Metadata: JsonDocument.Parse(row.metadata?.ToString() ?? "{}"),
            CreatedAt: DateTime.Parse(row.created_at.ToString()),
            UpdatedAt: DateTime.Parse(row.updated_at.ToString()));
    }

    private static DateTime? TryParseDateTime(dynamic value)
    {
        if (value == null || value == DBNull.Value)
            return null;
        return DateTime.Parse(value.ToString());
    }
}
