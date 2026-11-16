using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using OpenSearch.Client;

namespace NetJournal.Search.Integration.Tests;

/// <summary>
/// T2.3 — real OpenSearch (Testcontainers) coverage for the date drilldown, UNIFIED model
/// (design REV 2026-11-15): the drilled range lives in the MAIN bool, so every facet is
/// recomputed over the filtered set and reflects the active filters. Fixture is OpenSearch-only
/// (no Postgres/RabbitMQ) because SearchAsync touches only the index.
///
/// Seed (publishedAt fixed UTC; company chosen so the K1 rescope is a real proof — Gamma lives
/// in Jan-2026 and must be excluded from a June-2026 facet):
///   A 2026-01-01 [Gamma]   B 2026-06-01 [Beta]   C 2026-06-15 [Acme]   D 2025-06-01 [Beta]
///
/// Ruling vs plan: the plan's K1 line expected fac_companies(June 2026) = [Acme], but its own
/// seed puts B=Beta in June 2026, so the true value is [Beta, Acme]. The seed is augmented with
/// Gamma (Jan 2026) so the rescope is observable; assertions use the computed sets.
/// </summary>
public class DateDrilldownSearchIntegrationTests : IAsyncLifetime
{
    private readonly IContainer _opensearch = new DotNet.Testcontainers.Builders.ContainerBuilder(
            "opensearchproject/opensearch:2.17.0")
        .WithEnvironment("discovery.type", "single-node")
        .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true")
        .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
        .WithPortBinding(
            int.TryParse(Environment.GetEnvironmentVariable("TEST_OPENSEARCH_HOST_PORT"), out var p) ? p : 0,
            9200)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9200)))
        .Build();

    private OpenSearchClient? _osClient;
    private string _osUrl = string.Empty;
    private string _osIndexName = string.Empty;

    private static DateTime Utc(int y, int m, int d) => new(y, m, d, 0, 0, 0, DateTimeKind.Utc);

    private static JsonDocument Meta(params string[] companies) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new EntityMetadata(companies: companies)));

    private async Task SeedArticle(string url, DateTime publishedAt, string[] companies)
    {
        var article = new Article(
            Id: Guid.NewGuid(),
            Title: url,
            Content: "seed article",
            Url: url,
            SourceName: "seed",
            SourceType: "rss",
            PublishedAt: publishedAt,
            CollectedAt: DateTime.UtcNow,
            Status: "annotated",
            Metadata: Meta(companies),
            CreatedAt: DateTime.UtcNow,
            UpdatedAt: DateTime.UtcNow);

        var options = Options.Create(new SearchOptions { IndexName = _osIndexName });
        await new SearchRepository(options, _osUrl).IndexAsync(article, CancellationToken.None);
    }

    public async Task InitializeAsync()
    {
        await _opensearch.StartAsync();
        var uri = new Uri($"http://{_opensearch.Hostname}:{_opensearch.GetMappedPublicPort(9200)}");
        _osClient = new OpenSearchClient(new ConnectionSettings(uri));
        _osUrl = uri.ToString();
        _osIndexName = $"netjournal-date-{Guid.NewGuid():N}";

        // The client serializes a DateTime as epoch_millis, so an auto-detected `publishedAt`
        // would map to `long` and a calendar date_histogram on it fails ("all shards failed").
        // Declare it a `date` field explicitly; the other fields are dynamically mapped on
        // first index. Raw HTTP (like the e2e seed scripts) because the typed CreateIndex API
        // offers no clean way to set a single explicit mapping property here.
        using var http = new HttpClient();
        var create = await http.PutAsync($"{_osUrl.TrimEnd('/')}/{_osIndexName}",
            new StringContent("""
                { "mappings": { "properties": { "publishedAt": { "type": "date" } } } }
                """,
                System.Text.Encoding.UTF8, "application/json"));
        create.EnsureSuccessStatusCode();
        await SeedArticle("https://seed.test/a", Utc(2026, 1, 1), ["Gamma"]);
        await SeedArticle("https://seed.test/b", Utc(2026, 6, 1), ["Beta"]);
        await SeedArticle("https://seed.test/c", Utc(2026, 6, 15), ["Acme"]);
        await SeedArticle("https://seed.test/d", Utc(2025, 6, 1), ["Beta"]);
        // Deterministic: flush the auto-refresh so every search below sees all four docs.
        await _osClient.Indices.RefreshAsync(_osIndexName);
    }

    public async Task DisposeAsync()
    {
        if (_osClient != null && !string.IsNullOrEmpty(_osIndexName))
        {
            var exists = await _osClient.Indices.ExistsAsync(_osIndexName);
            if (exists.Exists)
                await _osClient.Indices.DeleteAsync(_osIndexName);
        }
        await _opensearch.StopAsync();
    }

    private Task<SearchResult> Search(ArticleSearchQuery q) =>
        new SearchRepository(
            Options.Create(new SearchOptions { IndexName = _osIndexName }), _osUrl)
        .SearchAsync(q, CancellationToken.None);

    private static ArticleSearchQuery Q(
        string? query = null, int? year = null, int? month = null, int? day = null,
        string[]? companies = null) =>
        new ArticleSearchQuery(
            Query: query, Companies: companies, Persons: null, Countries: null,
            Cities: null, Events: null, Tags: null,
            Year: year, Month: month, Day: day, Page: 1, PageSize: 20);

    [Fact]
    public async Task NoSelection_ReturnsAllHits_AndYearsDesc_WithEmptyMonthDayFacets()
    {
        var r = await Search(Q(year: null, month: null, day: null));

        r.Total.Should().Be(4);
        r.Facets.Years.Should().Equal(2026, 2025);   // key desc, most recent first
        r.Facets.Months.Should().BeEmpty();          // year not selected → not emitted
        r.Facets.Days.Should().BeEmpty();            // year+month not selected → not emitted
    }

    [Fact]
    public async Task YearSelected_FacetReflectsActiveFilter_AndScopesHits()
    {
        var r = await Search(Q(year: 2026));

        r.Facets.Years.Should().Equal(2026);          // unified model: facet shows the active year only
        r.Facets.Months.Should().Equal(1, 6);         // real months of 2026, asc
        r.Total.Should().Be(3);                       // A, B, C
    }

    [Fact]
    public async Task YearAndMonthSelected_DaysFacetAsc_AndHitsScopedToMonth()
    {
        var r = await Search(Q(year: 2026, month: 6));

        r.Facets.Days.Should().Equal(1, 15);          // real days of June 2026, asc
        r.Facets.Months.Should().Equal(6);
        r.Total.Should().Be(2);                       // B, C
    }

    [Fact]
    public async Task OtherYear_DoesNotLeakSelectedYearMonths()
    {
        var r = await Search(Q(year: 2025));

        r.Facets.Months.Should().Equal(6);            // 2025 has only June — 2026's months absent
        r.Total.Should().Be(1);                       // D
    }

    [Fact]
    public async Task KeywordFacet_RescopesToDrilledSelection()
    {
        var drilled = await Search(Q(year: 2026, month: 6));
        var unscoped = await Search(Q());

        // June 2026 holds B(Beta)+C(Acme); Gamma (Jan 2026) must be excluded.
        drilled.Facets.Companies.Should().BeEquivalentTo(new[] { "Beta", "Acme" });
        drilled.Facets.Companies.Should().NotContain("Gamma");
        unscoped.Facets.Companies.Should().BeEquivalentTo(new[] { "Gamma", "Beta", "Acme" });
    }

    [Fact]
    public async Task CompanyFilterCombinedWithYear_FullScopeIsAutomatic()
    {
        var r = await Search(Q(year: 2026, companies: new[] { "Acme" }));

        r.Total.Should().Be(1);                       // only C (Acme in 2026)
        r.Facets.Years.Should().Equal(2026);
        r.Facets.Months.Should().Equal(6);            // C is in June
        r.Facets.Companies.Should().BeEquivalentTo(new[] { "Acme" });
    }

    [Fact]
    public async Task CompanyFilterOn2025_ScopesToThatYearMonth()
    {
        var r = await Search(Q(year: 2025, companies: new[] { "Beta" }));

        r.Facets.Months.Should().Equal(6);            // D is June 2025
        r.Total.Should().Be(1);
    }
}
