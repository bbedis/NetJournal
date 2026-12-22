using Dapper;
using FluentAssertions;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NetJournal.Shared.Integration.Tests;

/// <summary>
/// CollectorSourceRepository (the collector_source table) — the Collector's source registry,
/// read once per collection cycle. Fresh postgres:17 container; the tables are created with the
/// exact DDL from docker/init-db.sql (a persistent dev volume won't re-run it, so the test
/// materializes it itself). market_provider is created too because collector_source.provider_id
/// is a real foreign key onto the SHARED registry, not a loose Guid.
/// </summary>
public class CollectorSourceRepositoryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private string ConnectionString => _container.GetConnectionString();
    private PostgresCollectorSourceRepository _repo = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _repo = new PostgresCollectorSourceRepository(ConnectionString);

        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();

        const string sql =
            "CREATE TABLE IF NOT EXISTS market_provider (" +
            "id UUID PRIMARY KEY DEFAULT gen_random_uuid(), " +
            "name TEXT UNIQUE NOT NULL, " +
            "base_url TEXT NOT NULL, " +
            "auth_header TEXT, " +
            "rate_per_min INT, " +
            "rate_per_day INT, " +
            "rate_per_month INT, " +
            "enabled BOOLEAN NOT NULL DEFAULT TRUE, " +
            "created_at TIMESTAMPTZ NOT NULL DEFAULT now(), " +
            "updated_at TIMESTAMPTZ NOT NULL DEFAULT now());" +
            "CREATE TABLE IF NOT EXISTS collector_source (" +
            "id UUID PRIMARY KEY DEFAULT gen_random_uuid(), " +
            "type TEXT NOT NULL, " +
            "url TEXT NOT NULL UNIQUE, " +
            "name TEXT, " +
            "rate_limit INT NOT NULL DEFAULT 5, " +
            "provider_id UUID REFERENCES market_provider(id), " +
            "cadence_minutes INT, " +
            "css_selector TEXT, " +
            "article_xpath TEXT, " +
            "enabled BOOLEAN NOT NULL DEFAULT TRUE, " +
            "created_at TIMESTAMPTZ NOT NULL DEFAULT now(), " +
            "updated_at TIMESTAMPTZ NOT NULL DEFAULT now());";

        await conn.ExecuteAsync(sql);
    }

    public async Task DisposeAsync() => await _container.StopAsync();

    private async Task<Guid> SeedProviderAsync(string name)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        return await conn.ExecuteScalarAsync<Guid>(
            "INSERT INTO market_provider (name, base_url) VALUES (@Name, 'https://x.test') RETURNING id",
            new { Name = name });
    }

    private async Task InsertAsync(string url, bool enabled, Guid? providerId = null, int? cadenceMinutes = null)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await conn.ExecuteAsync(
            "INSERT INTO collector_source (type, url, rate_limit, provider_id, cadence_minutes, enabled) " +
            "VALUES ('news', @Url, 5, @ProviderId, @CadenceMinutes, @Enabled)",
            new { Url = url, ProviderId = providerId, CadenceMinutes = cadenceMinutes, Enabled = enabled });
    }

    [Fact]
    public async Task GetEnabledAsync_EmptyTable_ReturnsEmpty()
    {
        var sources = await _repo.GetEnabledAsync();

        sources.Should().BeEmpty();
    }

    [Fact]
    public async Task GetEnabledAsync_ReturnsOnlyEnabledSources()
    {
        // A source disabled in the registry must stop being fetched without a restart, so the
        // filter has to live in the query rather than being left to the caller.
        await InsertAsync("https://a.test/rss", enabled: true);
        await InsertAsync("https://b.test/rss", enabled: false);

        var sources = (await _repo.GetEnabledAsync()).ToList();

        sources.Should().ContainSingle().Which.Url.Should().Be("https://a.test/rss");
    }

    [Fact]
    public async Task GetEnabledAsync_RoundtripsCadenceProviderAndSelectors()
    {
        var providerId = await SeedProviderAsync("marketaux");
        await using (var conn = new NpgsqlConnection(ConnectionString))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync(
                "INSERT INTO collector_source (type, url, name, rate_limit, provider_id, cadence_minutes, css_selector, article_xpath, enabled) " +
                "VALUES ('scraper', 'https://c.test', 'Le Monde', 3, @ProviderId, 240, 'article.title', '//div[@class=\"body\"]', TRUE)",
                new { ProviderId = providerId });
        }

        var source = (await _repo.GetEnabledAsync()).Should().ContainSingle().Subject;

        source.Type.Should().Be("scraper");
        source.Url.Should().Be("https://c.test");
        source.Name.Should().Be("Le Monde");
        source.RateLimit.Should().Be(3);
        source.ProviderId.Should().Be(providerId);
        source.CadenceMinutes.Should().Be(240);
        source.CssSelector.Should().Be("article.title");
        source.ArticleXPath.Should().Be("//div[@class=\"body\"]");
        source.Enabled.Should().BeTrue();
    }

    [Fact]
    public async Task GetEnabledAsync_UnscheduledSource_HasNullCadence()
    {
        // Null cadence is what keeps an RSS feed on the global poll cycle instead of being
        // throttled, so it has to survive the roundtrip as null rather than becoming 0.
        await InsertAsync("https://d.test/rss", enabled: true, cadenceMinutes: null);

        var source = (await _repo.GetEnabledAsync()).Should().ContainSingle().Subject;

        source.CadenceMinutes.Should().BeNull();
        source.ProviderId.Should().BeNull();
    }
}