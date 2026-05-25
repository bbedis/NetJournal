using Dapper;
using NetJournal.Collector.Domain.Entities;
using NetJournal.Collector.Infrastructure.Mapping;
using Npgsql;
using System.Data;
using System.Text.Json;

namespace NetJournal.Collector.Infrastructure.Repositories;

public class PostgresArticleRepository(string connectionString) : IArticleRepository
{
    public async Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(articles);

        var newArticles = new List<Article>();
        const string sql = @"
            INSERT INTO articles (id, title, content, url, source_name, source_type,
                published_at, collected_at, status, metadata, created_at, updated_at, url_hash)
            VALUES (@Id, @Title, @Content, @Url, @SourceName, @SourceType,
                @PublishedAt, @CollectedAt, @Status, CAST(@Metadata AS jsonb), @CreatedAt, @UpdatedAt, @UrlHash)
            ON CONFLICT (url_hash) DO NOTHING
            RETURNING id, title, content, url, source_name, source_type,
                published_at, collected_at, status, metadata, created_at, updated_at";

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        foreach (var article in articles)
        {
            var parameters = new DynamicParameters();
            parameters.Add("Id", article.Id);
            parameters.Add("Title", article.Title);
            parameters.Add("Content", article.Content ?? string.Empty);
            parameters.Add("Url", article.Url);
            parameters.Add("SourceName", article.SourceName);
            parameters.Add("SourceType", article.SourceType);
            parameters.Add("PublishedAt", article.PublishedAt?.ToUniversalTime() as object);
            parameters.Add("CollectedAt", article.CollectedAt);
            parameters.Add("Status", article.Status);
            parameters.Add("Metadata", article.Metadata.RootElement.GetRawText() ?? "{}");
            parameters.Add("CreatedAt", article.CreatedAt);
            parameters.Add("UpdatedAt", article.UpdatedAt);
            parameters.Add("UrlHash", article.UrlHash);

            // ✅ FIXED: Dapper does NOT accept CancellationToken
            var row = await conn.QueryFirstOrDefaultAsync<dynamic>(sql, parameters)
                .ConfigureAwait(false);

            if (row is not null)
                newArticles.Add(ArticleMap.MapFrom(row));
        }

        return newArticles;
    }

    public async Task<Article?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = "SELECT * FROM articles WHERE id = @Id";
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(sql, new { Id = id })
            .ConfigureAwait(false);

        return row is null ? null : ArticleMap.MapFrom(row);
    }

    public async Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = "SELECT * FROM articles WHERE url = @Url";
        var row = await conn.QueryFirstOrDefaultAsync<dynamic>(sql, new { Url = url })
            .ConfigureAwait(false);

        return row is null ? null : ArticleMap.MapFrom(row);
    }
}