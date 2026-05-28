using System.Data;
using System.Text.Json;
using Dapper;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using Npgsql;
using NpgsqlTypes;

namespace NetJournal.Annotator.Infrastructure.Repositories;

public class JsonbTypeHandler<T> : SqlMapper.TypeHandler<T> where T : notnull
{
    public override void SetValue(IDbDataParameter parameter, T? value)
    {
        if (value == null)
        {
            parameter.Value = DBNull.Value;
            return;
        }
        var json = JsonSerializer.Serialize(value, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never
        });
        parameter.Value = json;
        if (parameter is NpgsqlParameter np)
            np.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Json;
    }

    public override T Parse(object value)
    {
        if (value == null || value == DBNull.Value)
            throw new ArgumentException("Cannot parse null into non-nullable type");
        var json = value.ToString()!;
        return System.Text.Json.JsonSerializer.Deserialize<T>(json, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidOperationException($"Deserialization of {typeof(T).Name} returned null");
    }
}

public class AnnotatorPostgresRepository(string connectionString) : IArticleRepository
{
    public async Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default)
    {
        throw new NotImplementedException("Annotator does not insert articles.");
    }

    public async Task<Article?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = "SELECT id, title, content, url, source_name, source_type, published_at, collected_at, status, metadata, created_at, updated_at FROM articles WHERE id = @Id";
        var row = await conn.QueryFirstOrDefaultAsync<ArticleRow>(sql, new { Id = id })
            .ConfigureAwait(false);

        if (row is null) return null;

        var metadata = row.Metadata ?? new EntityMetadata();

        return new Article(
            Id: row.Id,
            Title: row.Title,
            Content: row.Content ?? "",
            Url: row.Url,
            SourceName: row.SourceName ?? "",
            SourceType: row.SourceType ?? "",
            PublishedAt: row.PublishedAt,
            CollectedAt: row.CollectedAt,
            Status: row.Status,
            Metadata: System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(metadata))!,
            CreatedAt: row.CreatedAt,
            UpdatedAt: row.UpdatedAt);
    }

    public Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default)
    {
        throw new NotImplementedException("Annotator does not look up by URL.");
    }

    public async Task UpdateAsync(Article article, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = @"
            UPDATE articles
            SET status = @Status,
                metadata = CAST(@Metadata AS jsonb),
                updated_at = @UpdatedAt
            WHERE id = @Id";

        var metadata = System.Text.Json.JsonSerializer.Deserialize<EntityMetadata>(
            article.Metadata.RootElement.GetRawText(),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new EntityMetadata();

        var jsonMetadata = System.Text.Json.JsonSerializer.Serialize(metadata, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never
        });

        await conn.ExecuteAsync(sql, new
        {
            Id = article.Id,
            Status = article.Status,
            Metadata = jsonMetadata,
            UpdatedAt = DateTime.UtcNow
        }).ConfigureAwait(false);
    }

    private sealed class ArticleRow
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = "";
        public string? Content { get; set; }
        public string Url { get; set; } = "";
        public string? SourceName { get; set; }
        public string? SourceType { get; set; }
        public DateTime? PublishedAt { get; set; }
        public DateTime CollectedAt { get; set; }
        public string Status { get; set; } = "";
        public EntityMetadata? Metadata { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
