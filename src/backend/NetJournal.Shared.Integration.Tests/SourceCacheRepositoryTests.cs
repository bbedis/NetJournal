using Dapper;
using FluentAssertions;
using NetJournal.Shared.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Repositories;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NetJournal.Shared.Integration.Tests;

/// <summary>
/// SourceCacheRepository (the source_cache table) — the per-source mutable collection state
/// shared across collector replicas: ETag / Last-Modified validators (conditional GET) and
/// the 429 cooldown (next_attempt_at). Fresh postgres:17 container; the table is created with
/// the exact DDL from docker/init-db.sql (a persistent dev volume won't re-run it, so the test
/// materializes it itself).
/// </summary>
public class SourceCacheRepositoryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private string ConnectionString => _container.GetConnectionString();
    private SourceCacheRepository _repo = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _repo = new SourceCacheRepository(ConnectionString);

        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();

        const string sql =
            "CREATE TABLE IF NOT EXISTS source_cache (" +
            "source_url TEXT PRIMARY KEY, " +
            "etag TEXT, " +
            "last_modified TIMESTAMPTZ, " +
            "next_attempt_at TIMESTAMPTZ, " +
            "updated_at TIMESTAMPTZ NOT NULL DEFAULT now());";

        await conn.ExecuteAsync(sql);
    }

    public async Task DisposeAsync() => await _container.StopAsync();

    // Postgres stores timestamps at microsecond resolution: truncate to microseconds so the
    // roundtrip comparison is exact.
    private static DateTime ToMicroseconds(DateTime value)
        => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    [Fact]
    public async Task GetAsync_EmptyTable_ReturnsNull()
    {
        var entry = await _repo.GetAsync("https://example.com/rss");

        entry.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_ThenGet_RoundtripsValidatorsAndCooldown()
    {
        var entry = new SourceCacheEntry(
            SourceUrl: "https://example.com/rss",
            ETag: "\"v1-abc\"",
            LastModified: ToMicroseconds(DateTime.UtcNow.AddHours(-1)),
            NextAttemptAtUtc: ToMicroseconds(DateTime.UtcNow.AddHours(2)));

        await _repo.UpsertAsync(entry);
        var found = await _repo.GetAsync(entry.SourceUrl);

        found.Should().NotBeNull();
        found!.SourceUrl.Should().Be(entry.SourceUrl);
        found.ETag.Should().Be(entry.ETag);
        found.LastModified.Should().Be(entry.LastModified);
        found.NextAttemptAtUtc.Should().Be(entry.NextAttemptAtUtc);
    }

    [Fact]
    public async Task GetAsync_ReadsUpdatedAt_AsLastWriteNotNullLastSuccess()
    {
        // updated_at is the row's own stamp: a 304 and a 429 both bump it. It is read so an
        // operator can see when a source was last looked at — never as "last time we got
        // articles", which is why the value is named LastWrittenAtUtc and not LastSuccessAtUtc.
        const string url = "https://example.com/rss";
        await _repo.UpsertAsync(new SourceCacheEntry(url, "\"v1\"", null, null));

        var found = await _repo.GetAsync(url);

        found!.LastWrittenAtUtc.Should().NotBeNull();
        found.LastWrittenAtUtc!.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task UpsertAsync_Nulls_RoundtripAsNulls()
    {
        var entry = new SourceCacheEntry("https://example.com/rss", null, null, null);

        await _repo.UpsertAsync(entry);
        var found = await _repo.GetAsync(entry.SourceUrl);

        found.Should().NotBeNull();
        found!.ETag.Should().BeNull();
        found.LastModified.Should().BeNull();
        found.NextAttemptAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_ClearsCooldown_WhenNextAttemptIsNull()
    {
        const string url = "https://example.com/rss";
        await _repo.UpsertAsync(new SourceCacheEntry(url, "\"old\"", null, DateTime.UtcNow.AddHours(5)));

        // A 200 response clears the cooldown (next_attempt_at = NULL) and refreshes validators.
        await _repo.UpsertAsync(new SourceCacheEntry(url, "\"new\"", ToMicroseconds(DateTime.UtcNow.AddMinutes(-30)), null));

        var found = await _repo.GetAsync(url);

        found.Should().NotBeNull();
        found!.ETag.Should().Be("\"new\"");
        found.NextAttemptAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task UpsertAsync_Twice_UpdatesSameRow_WithoutError()
    {
        const string url = "https://example.com/rss";
        await _repo.UpsertAsync(new SourceCacheEntry(url, "\"a\"", null, null));
        await _repo.UpsertAsync(new SourceCacheEntry(url, "\"b\"", null, null));

        // Idempotent ON CONFLICT DO UPDATE — still exactly one row, with the last values.
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        var count = await conn.ExecuteScalarAsync<int>("SELECT count(*) FROM source_cache WHERE source_url = @Url", new { Url = url });
        count.Should().Be(1);

        (await _repo.GetAsync(url))!.ETag.Should().Be("\"b\"");
    }

    [Fact]
    public async Task UpsertAsync_Concurrent_SameRow_NoError()
    {
        // N parallel collection tasks + replicas upsert the same row concurrently
        // (design rev b §3) — the upsert must be concurrency-safe.
        const string url = "https://example.com/rss";
        var tasks = Enumerable.Range(0, 10).Select(i =>
            _repo.UpsertAsync(new SourceCacheEntry(url, $"\"v{i}\"", null, null)));

        // Task.WhenAll throws if any upsert faulted — reaching here means all 10 succeeded
        // concurrently on the same row without error.
        await Task.WhenAll(tasks);
        (await _repo.GetAsync(url)).Should().NotBeNull();
    }
}
