using Dapper;
using NetJournal.Shared.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Repositories;
using Npgsql;

namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="ISourceCacheRepository"/>. This is the only file that
/// may touch Npgsql for the source-state concern (decoupling rule). Each call opens its own
/// connection (pool-managed): a 429 cooldown write or a validator refresh is one small
/// statement — at the global parallel cap of 2 that stays far below the pool.
/// </summary>
public sealed class PostgresSourceCache(string connectionString) : ISourceCacheRepository
{
    // Snake_case auto-props mirror the source_cache columns exactly, the way
    // PostgresArticleRepository.ArticleRow does: Dapper binds a column to a same-named
    // property, so PascalCase would not map etag/last_modified/next_attempt_at.
    private sealed class CacheRow
    {
        public string? etag { get; set; }
        public DateTime? last_modified { get; set; }
        public DateTime? next_attempt_at { get; set; }
    }

    public async Task<SourceCacheEntry?> GetAsync(string sourceUrl, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceUrl);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<CacheRow>(
            "SELECT etag, last_modified, next_attempt_at FROM source_cache WHERE source_url = @SourceUrl",
            new { SourceUrl = sourceUrl }).ConfigureAwait(false);

        return row is null
            ? null
            : new SourceCacheEntry(sourceUrl, row.etag, row.last_modified, row.next_attempt_at);
    }

    public async Task UpsertAsync(SourceCacheEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        const string sql = """
            INSERT INTO source_cache (source_url, etag, last_modified, next_attempt_at)
            VALUES (@SourceUrl, @ETag, @LastModified, @NextAttemptAtUtc)
            ON CONFLICT (source_url) DO UPDATE SET
                etag = EXCLUDED.etag,
                last_modified = EXCLUDED.last_modified,
                next_attempt_at = EXCLUDED.next_attempt_at,
                updated_at = now()
            """;

        await conn.ExecuteAsync(sql, entry).ConfigureAwait(false);
    }
}
