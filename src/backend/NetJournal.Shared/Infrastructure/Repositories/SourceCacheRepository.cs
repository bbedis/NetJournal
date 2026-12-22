using Dapper;
using NetJournal.Shared.Domain.ValueObjects;
using Npgsql;

namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// Postgres implementation of <see cref="ISourceCacheRepository"/>. This is the only file that
/// may touch Npgsql for the source-state concern (decoupling rule). Each call opens its own
/// connection (pool-managed): a 429 cooldown write or a validator refresh is one small
/// statement — at the global parallel cap of 2 that stays far below the pool.
/// </summary>
public sealed class SourceCacheRepository(string connectionString) : ISourceCacheRepository
{
    // snake_case Postgres columns (etag, last_modified, next_attempt_at) map to PascalCase C#
    // properties (ETag, LastModified, NextAttemptAt) via Dapper's opt-in underscore matching
    // (global, opt-in since Dapper 1.29). Enabled once here so the row maps with no snake_case
    // member on the C# side and no per-query alias. Exact/snake matching keeps precedence, so this
    // can only *add* a mapping — it cannot shadow the exact match other Dapper rows (e.g.
    // ArticleRow) already rely on.
    static SourceCacheRepository()
    {
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    // PascalCase auto-props, the C# convention; column -> property is handled by the flag above.
    private sealed class CacheRow
    {
        public string? ETag { get; set; }
        public DateTime? LastModified { get; set; }
        public DateTime? NextAttemptAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public async Task<SourceCacheEntry?> GetAsync(string sourceUrl, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceUrl);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        var row = await conn.QueryFirstOrDefaultAsync<CacheRow>(
            "SELECT etag, last_modified, next_attempt_at, updated_at FROM source_cache WHERE source_url = @SourceUrl",
            new { SourceUrl = sourceUrl }).ConfigureAwait(false);

        return row is null
            ? null
            : new SourceCacheEntry(sourceUrl, row.ETag, row.LastModified, row.NextAttemptAt, row.UpdatedAt);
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
