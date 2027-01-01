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
        public Guid? batch_id { get; set; }
    }

    public async Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(articles);

        var articleList = articles.ToList();
        if (!articleList.Any())
            return [];

        var distinctArticles = articleList.DistinctBy(a => a.UrlHash).ToList();

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using var trans = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // 1. Create temporary table for bulk import within transaction
        await using (var cmd = new NpgsqlCommand(@"
            CREATE TEMP TABLE temp_articles (
                id UUID, title TEXT, content TEXT, url TEXT, source_name TEXT, source_type TEXT,
                published_at TIMESTAMPTZ, collected_at TIMESTAMPTZ, status TEXT, metadata JSONB,
                created_at TIMESTAMPTZ, updated_at TIMESTAMPTZ, url_hash TEXT, batch_id UUID
            ) ON COMMIT DROP;", conn, trans))
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // 2. Use Binary COPY for maximum throughput
        using (var writer = conn.BeginBinaryImport("COPY temp_articles FROM STDIN (FORMAT BINARY)"))
        {
            foreach (var article in distinctArticles)
            {
                writer.StartRow();
                writer.Write(article.Id, NpgsqlTypes.NpgsqlDbType.Uuid);
                writer.Write(article.Title, NpgsqlTypes.NpgsqlDbType.Text);
                writer.Write(article.Content, NpgsqlTypes.NpgsqlDbType.Text);
                writer.Write(article.Url, NpgsqlTypes.NpgsqlDbType.Text);
                writer.Write(article.SourceName, NpgsqlTypes.NpgsqlDbType.Text);
                writer.Write(article.SourceType, NpgsqlTypes.NpgsqlDbType.Text);
                if (article.PublishedAt.HasValue)
                    writer.Write(article.PublishedAt.Value.ToUniversalTime(), NpgsqlTypes.NpgsqlDbType.TimestampTz);
                else
                    writer.WriteNull();
                writer.Write(article.CollectedAt.ToUniversalTime(), NpgsqlTypes.NpgsqlDbType.TimestampTz);
                writer.Write(article.Status, NpgsqlTypes.NpgsqlDbType.Text);
                writer.Write(article.Metadata.RootElement.GetRawText(), NpgsqlTypes.NpgsqlDbType.Jsonb);
                writer.Write(article.CreatedAt.ToUniversalTime(), NpgsqlTypes.NpgsqlDbType.TimestampTz);
                writer.Write(article.UpdatedAt.ToUniversalTime(), NpgsqlTypes.NpgsqlDbType.TimestampTz);
                writer.Write(article.UrlHash, NpgsqlTypes.NpgsqlDbType.Text);
                if (article.BatchId.HasValue)
                    writer.Write(article.BatchId.Value, NpgsqlTypes.NpgsqlDbType.Uuid);
                else
                    writer.WriteNull();
            }
            writer.Complete();
        }

        // 3. Perform deduplicated merge into main table
        const string mergeSql = @"
            INSERT INTO articles (id, title, content, url, source_name, source_type, published_at, collected_at, status, metadata, created_at, updated_at, url_hash, batch_id)
            SELECT id, title, content, url, source_name, source_type, published_at, collected_at, status, metadata, created_at, updated_at, url_hash, batch_id
            FROM temp_articles
            ON CONFLICT (url_hash) DO NOTHING
            RETURNING id, title, content, url, source_name, source_type, published_at, collected_at, status, metadata, created_at, updated_at, batch_id";

        var resultRows = await conn.QueryAsync<ArticleRow>(mergeSql, transaction: trans).ConfigureAwait(false);

        await trans.CommitAsync(ct).ConfigureAwait(false);

        return resultRows.Select(MapFrom).ToList();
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

    public async Task<IEnumerable<Article>> GetByStatusAsync(string status, int limit, DateTime? olderThanUtc = null, CancellationToken ct = default)
    {
        if (limit <= 0)
            return Array.Empty<Article>();

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // Parameterized + idx_status; newest collected first so the export captures the freshest
        // backlog. Dapper does not inline text params, so the age gate is a second SQL variant
        // rather than an interpolated token: when olderThanUtc is set we drain only STALE rows,
        // aged from collected_at — the moment the collector wrote them, which does not move when
        // a later pass touches the row.
        const string sqlNoAge = @"SELECT * FROM articles
                                   WHERE status = @Status
                                   ORDER BY collected_at DESC
                                   LIMIT @Limit";
        const string sqlAge = @"SELECT * FROM articles
                                 WHERE status = @Status
                                 AND collected_at < @Cutoff
                                 ORDER BY collected_at DESC
                                 LIMIT @Limit";
        object? args = olderThanUtc is null
            ? new { Status = status, Limit = limit }
            : new { Status = status, Cutoff = olderThanUtc.Value, Limit = limit };
        var rows = await conn.QueryAsync<ArticleRow>(olderThanUtc is null ? sqlNoAge : sqlAge, args)
            .ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
    }

    public async Task<IEnumerable<Article>> SearchByTitleAsync(
        string term, int limit, CancellationToken ct = default, DateTime? sinceUtc = null)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(term))
            return Array.Empty<Article>();

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // Parameterized ILIKE (case-insensitive) on title OR an annotation tag, newest first.
        // No index on title yet: this is a daily-cadence read of a few thousand rows, not a
        // search path — add one only if the Market article CronJob makes it hot. Metadata keys
        // are PascalCase (Companies/Tags/…), so the tag leg reads metadata->'Tags'.
        // The window is a second SQL variant, as in GetByStatusAsync: a possibly-null parameter
        // in "@Since IS NULL OR …" is a type Postgres cannot infer (42P08).
        const string match = @"SELECT * FROM articles
                               WHERE (title ILIKE @Pattern
                                      OR EXISTS (
                                           SELECT 1 FROM jsonb_array_elements_text(metadata->'Tags') AS t(value)
                                           WHERE t.value ILIKE @Pattern
                                       ))";
        const string order = @" ORDER BY published_at DESC NULLS LAST LIMIT @Limit";
        const string sql = match + order;
        const string sqlSince = match + " AND published_at >= @Since" + order;

        var pattern = $"%{term.Trim()}%";
        object? args = sinceUtc is null
            ? new { Pattern = pattern, Limit = limit }
            : new { Pattern = pattern, Limit = limit, Since = sinceUtc.Value };
        var rows = await conn.QueryAsync<ArticleRow>(sinceUtc is null ? sql : sqlSince, args)
            .ConfigureAwait(false);

        return rows.Select(MapFrom).ToList();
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
            UpdatedAt: row.updated_at,
            BatchId: row.batch_id);
    }

    public async Task<BatchCounts> CountBatchAsync(Guid batchId, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        // One round trip for the completion check: remaining = the rows the Annotator/Indexer
        // have not finished with; total = the batch's successes only (annotated + indexed) —
        // failed and skipped rows complete the batch but are deliberately not announced.
        const string sql = @"
            SELECT count(*) FILTER (WHERE status IN ('pending_annotation', 'annotated')) AS remaining,
                   count(*) FILTER (WHERE status IN ('annotated', 'indexed')) AS total
            FROM articles
            WHERE batch_id = @BatchId";

        var row = await conn.QueryFirstOrDefaultAsync<BatchCountsRow>(sql, new { BatchId = batchId })
            .ConfigureAwait(false);

        return row is null ? new BatchCounts(0, 0) : new BatchCounts(row.remaining, row.total);
    }

    private class BatchCountsRow
    {
        public int remaining { get; set; }
        public int total { get; set; }
    }
}
