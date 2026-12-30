using Dapper;
using MassTransit;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NSubstitute;
using NetJournal.Market.Infrastructure.Repositories;
using System.Text.Json.Nodes;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NetJournal.Market.Integration.Tests;

/// <summary>
/// Market repositories (the market_* tables) against a fresh postgres:17 container. The schema
/// is materialized with the exact DDL from docker/init-db.sql (a persistent dev volume won't
/// re-run it, so the test creates the tables itself — same convention as
/// NetJournal.Shared.Integration.Tests).
/// </summary>
public class MarketRepositoryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private string ConnectionString => _container.GetConnectionString();

    private PostgresMarketProviderRepository _providers = null!;
    private PostgresMarketInstrumentRepository _instruments = null!;
    private PostgresMarketInstrumentSourceRepository _sources = null!;
    private PostgresMarketProviderUsageRepository _usage = null!;
    private PostgresMarketQuoteRepository _quotes = null!;
    private PostgresMarketRunRepository _runs = null!;
    private PostgresMarketArticleRepository _articles = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _providers = new PostgresMarketProviderRepository(ConnectionString);
        _instruments = new PostgresMarketInstrumentRepository(ConnectionString);
        _sources = new PostgresMarketInstrumentSourceRepository(ConnectionString);
        _usage = new PostgresMarketProviderUsageRepository(ConnectionString);
        _quotes = new PostgresMarketQuoteRepository(ConnectionString);
        _runs = new PostgresMarketRunRepository(ConnectionString);
        _articles = new PostgresMarketArticleRepository(ConnectionString);

        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();

        const string sql = """
            CREATE TABLE IF NOT EXISTS market_provider (
              id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
              name           TEXT UNIQUE NOT NULL,
              base_url       TEXT NOT NULL,
              auth_header    TEXT,
              rate_per_min   INT,
              rate_per_day   INT,
              rate_per_month INT,
              enabled        BOOLEAN NOT NULL DEFAULT TRUE,
              created_at     TIMESTAMPTZ NOT NULL DEFAULT now(),
              updated_at     TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS market_provider_usage (
              provider_id UUID NOT NULL REFERENCES market_provider(id),
              usage_date  DATE NOT NULL,
              calls       INT  NOT NULL DEFAULT 0,
              PRIMARY KEY (provider_id, usage_date)
            );
            CREATE TABLE IF NOT EXISTS market_instrument (
              id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
              symbol           TEXT NOT NULL,
              name             TEXT NOT NULL,
              kind             TEXT NOT NULL,
              continent        TEXT,
              country          TEXT,
              currency         TEXT,
              provider_id      UUID NOT NULL REFERENCES market_provider(id),
              fetch_frequency  TEXT NOT NULL DEFAULT 'daily',
              enabled          BOOLEAN NOT NULL DEFAULT TRUE,
              last_fetched_at  TIMESTAMPTZ,
              next_attempt_at  TIMESTAMPTZ,
              market_tz        TEXT,
              market_close     TIME,
              created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
              updated_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
              UNIQUE (provider_id, symbol)
            );
            CREATE INDEX IF NOT EXISTS idx_market_instrument_kind_country ON market_instrument(kind, country);
            CREATE TABLE IF NOT EXISTS market_instrument_source (
              id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
              instrument_id   UUID NOT NULL REFERENCES market_instrument(id),
              provider_id     UUID NOT NULL REFERENCES market_provider(id),
              provider_symbol TEXT NOT NULL,
              position        INT  NOT NULL,
              UNIQUE (instrument_id, position),
              UNIQUE (instrument_id, provider_id)
            );
            CREATE TABLE IF NOT EXISTS market_quote (
              id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
              instrument_id  UUID NOT NULL REFERENCES market_instrument(id),
              quote_date     DATE NOT NULL,
              open           NUMERIC,
              high           NUMERIC,
              low            NUMERIC,
              close          NUMERIC NOT NULL,
              volume         BIGINT,
              currency       TEXT,
              provider       TEXT NOT NULL,
              collected_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
              UNIQUE (instrument_id, quote_date)
            );
            CREATE INDEX IF NOT EXISTS idx_market_quote_instrument_date ON market_quote(instrument_id, quote_date);
            CREATE TABLE IF NOT EXISTS market_collection_run (
              id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
              run_mode           TEXT NOT NULL,
              started_at         TIMESTAMPTZ NOT NULL,
              finished_at        TIMESTAMPTZ,
              status             TEXT NOT NULL,
              instruments_total  INT NOT NULL DEFAULT 0,
              quotes_written     INT NOT NULL DEFAULT 0,
              errors             JSONB NOT NULL DEFAULT '[]'
            );
            CREATE TABLE IF NOT EXISTS market_article (
              id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
              topic_key      TEXT NOT NULL,
              language       TEXT NOT NULL,
              title          TEXT NOT NULL,
              body           TEXT NOT NULL,
              status         TEXT NOT NULL DEFAULT 'draft',
              model          TEXT NOT NULL,
              instruments    JSONB NOT NULL,
              news_refs      JSONB NOT NULL,
              generated_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
              published_at   TIMESTAMPTZ,
              UNIQUE (topic_key, language)
            );
            ALTER TABLE market_article ADD COLUMN IF NOT EXISTS regenerating_at TIMESTAMPTZ;
            """;
        await conn.ExecuteAsync(sql);
    }

    public async Task DisposeAsync() => await _container.StopAsync();

    // Postgres stores timestamps at microsecond resolution: truncate so roundtrip comparison is exact.
    private static DateTime ToMicroseconds(DateTime value)
        => value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));

    private async Task<(MarketProvider provider, MarketInstrument instrument)> SeedProviderAndInstrumentAsync(
        string name = "eodhd", string symbol = "AAPL")
    {
        var provider = new MarketProvider(
            Id: Guid.NewGuid(),
            Name: name,
            BaseUrl: "https://example.test",
            AuthHeader: "EODHD_API_KEY",
            RatePerMin: 20,
            RatePerDay: 20,
            RatePerMonth: null,
            Enabled: true);
        await _providers.InsertAsync(provider);

        var instrument = new MarketInstrument(
            Id: Guid.NewGuid(),
            Symbol: symbol,
            Name: "Apple Inc.",
            Kind: "stock",
            Continent: "North America",
            Country: "US",
            Currency: "USD",
            ProviderId: provider.Id,
            FetchFrequency: "daily",
            Enabled: true);
        await _instruments.InsertAsync(instrument);

        return (provider, instrument);
    }

    // ---------- provider CRUD ----------

    [Fact]
    public async Task Provider_InsertGet_ByIdAndName_Roundtrips()
    {
        var provider = new MarketProvider(
            Id: Guid.NewGuid(), Name: "frankfurter", BaseUrl: "https://api.frankfurter.dev/v2",
            AuthHeader: null, RatePerMin: null, RatePerDay: null, RatePerMonth: null, Enabled: true);

        await _providers.InsertAsync(provider);

        var byId = await _providers.GetByIdAsync(provider.Id);
        var byName = await _providers.GetByNameAsync("frankfurter");

        byId!.Name.Should().Be("frankfurter");
        byId.RatePerMin.Should().BeNull();
        byName!.Id.Should().Be(provider.Id);
    }

    [Fact]
    public async Task Provider_ListAll_ReturnsInserted()
    {
        await _providers.InsertAsync(new MarketProvider(Guid.NewGuid(), "a", "https://a.test", null, null, null, null, true));
        await _providers.InsertAsync(new MarketProvider(Guid.NewGuid(), "b", "https://b.test", null, null, null, null, false));

        var all = (await _providers.GetAllAsync()).ToList();

        all.Should().HaveCount(2);
        all.Select(p => p.Name).Should().BeEquivalentTo(["a", "b"]);
    }

    [Fact]
    public async Task Provider_Update_RoundtripsQuotasAndEnabled()
    {
        var provider = new MarketProvider(Guid.NewGuid(), "eodhd", "https://eodhd.com", "EODHD_API_KEY", 20, 20, null, true);
        await _providers.InsertAsync(provider);

        await _providers.UpdateAsync(provider with { RatePerDay = 30, Enabled = false });

        var updated = await _providers.GetByIdAsync(provider.Id);
        updated!.RatePerDay.Should().Be(30);
        updated.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task Provider_Delete_RemovesRow()
    {
        var provider = new MarketProvider(Guid.NewGuid(), "tmp", "https://t.test", null, null, null, null, true);
        await _providers.InsertAsync(provider);

        await _providers.DeleteAsync(provider.Id);

        (await _providers.GetByIdAsync(provider.Id)).Should().BeNull();
    }

    [Fact]
    public async Task Provider_InsertDuplicateName_Throws()
    {
        var first = new MarketProvider(Guid.NewGuid(), "dup", "https://1.test", null, null, null, null, true);
        await _providers.InsertAsync(first);

        var act = async () => await _providers.InsertAsync(new MarketProvider(Guid.NewGuid(), "dup", "https://2.test", null, null, null, null, true));

        await act.Should().ThrowAsync<PostgresException>();
    }

    // ---------- instrument CRUD ----------

    [Fact]
    public async Task Instrument_InsertGet_Roundtrips()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();

        var found = await _instruments.GetByIdAsync(instrument.Id);

        found!.Symbol.Should().Be("AAPL");
        found.Kind.Should().Be("stock");
        found.Country.Should().Be("US");
        found.NextAttemptAt.Should().BeNull();
    }

    [Fact]
    public async Task Instrument_ListByProvider_FiltersCorrectly()
    {
        var (provider, _) = await SeedProviderAndInstrumentAsync("eodhd", "AAPL");
        var other = new MarketProvider(Guid.NewGuid(), "tiingo", "https://t.test", "TIINGO_API_KEY", null, 1000, 500, true);
        await _providers.InsertAsync(other);
        await _instruments.InsertAsync(new MarketInstrument(Guid.NewGuid(), "MSFT", "Microsoft", "stock", "North America", "US", "USD", other.Id, "daily", true));

        var list = (await _instruments.GetByProviderAsync(provider.Id)).ToList();

        list.Should().HaveCount(1);
        list[0].Symbol.Should().Be("AAPL");
    }

    [Fact]
    public async Task Instrument_ListAll_ReturnsAll()
    {
        await SeedProviderAndInstrumentAsync("eodhd", "AAPL");
        await SeedProviderAndInstrumentAsync("tiingo", "MSFT");

        var all = (await _instruments.GetAllAsync()).ToList();

        all.Should().HaveCount(2);
    }

    [Fact]
    public async Task Instrument_Update_TogglesEnabledAndCooldown()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var cooldown = ToMicroseconds(DateTime.UtcNow.AddHours(1));

        await _instruments.UpdateAsync(instrument with { Enabled = false, NextAttemptAt = cooldown });

        var updated = await _instruments.GetByIdAsync(instrument.Id);
        updated!.Enabled.Should().BeFalse();
        updated.NextAttemptAt.Should().Be(cooldown);
    }

    [Fact]
    public async Task Instrument_Delete_RemovesRow()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();

        await _instruments.DeleteAsync(instrument.Id);

        (await _instruments.GetByIdAsync(instrument.Id)).Should().BeNull();
    }

    [Fact]
    public async Task Instrument_InsertDuplicateProviderSymbol_Throws()
    {
        var (provider, first) = await SeedProviderAndInstrumentAsync();

        var act = async () => await _instruments.InsertAsync(new MarketInstrument(
            Guid.NewGuid(), "AAPL", "Apple Again", "stock", null, "US", "USD", provider.Id, "daily", true));

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task Instrument_MarketHours_Roundtrip_AndSurviveAdminUpdate()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var gated = instrument with
        {
            Id = Guid.NewGuid(), Symbol = "MSFT",
            MarketTz = "America/New_York", MarketClose = new TimeOnly(16, 0)
        };
        await _instruments.InsertAsync(gated);

        var read = await _instruments.GetByIdAsync(gated.Id);
        read!.MarketTz.Should().Be("America/New_York");
        read.MarketClose.Should().Be(new TimeOnly(16, 0));

        // The admin update path carries no session hours — the UPDATE must not wipe them.
        await _instruments.UpdateAsync(gated with { Name = "Renamed", MarketTz = null, MarketClose = null });

        var after = await _instruments.GetByIdAsync(gated.Id);
        after!.Name.Should().Be("Renamed");
        after.MarketTz.Should().Be("America/New_York");
        after.MarketClose.Should().Be(new TimeOnly(16, 0));
    }

    // ---------- quote upsert idempotency ----------

    [Fact]
    public async Task Quote_Upsert_SameInstrumentDate_UpdatesNotDuplicates()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var date = new DateOnly(2026, 12, 15);

        var first = new MarketQuote(Guid.NewGuid(), instrument.Id, date, 100m, 110m, 90m, 105m, 1000, "USD", "eodhd", ToMicroseconds(DateTime.UtcNow));
        await _quotes.UpsertAsync(first);
        var second = first with { Id = Guid.NewGuid(), Close = 120m };
        await _quotes.UpsertAsync(second);

        var rows = (await _quotes.GetByInstrumentAsync(instrument.Id)).ToList();
        rows.Should().HaveCount(1);
        rows[0].Close.Should().Be(120m);
        rows[0].Provider.Should().Be("eodhd");
    }

    [Fact]
    public async Task Quote_Upsert_DifferentDates_KeepsBothRows()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();

        await _quotes.UpsertAsync(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 14), 100m, 110m, 90m, 105m, 1000, "USD", "eodhd", DateTime.UtcNow));
        await _quotes.UpsertAsync(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 15), 105m, 115m, 95m, 110m, 1100, "USD", "eodhd", DateTime.UtcNow));

        var rows = (await _quotes.GetByInstrumentAsync(instrument.Id)).ToList();

        rows.Should().HaveCount(2);
    }

    // ---------- quota queries ----------

    [Fact]
    public async Task Quote_CountCollectedSince_CountsRowsInWindow()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var now = DateTime.UtcNow;

        await _quotes.UpsertAsync(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 16), 100m, 110m, 90m, 105m, 1000, "USD", "eodhd", now));
        await _quotes.UpsertAsync(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 15), 100m, 110m, 90m, 105m, 1000, "USD", "eodhd", now.AddHours(-30)));

        var sinceYesterday = await _quotes.CountCollectedSinceAsync(now.AddHours(-24));

        sinceYesterday.Should().Be(1);
        var sinceWeek = await _quotes.CountCollectedSinceAsync(now.AddDays(-7));
        sinceWeek.Should().Be(2);
    }

    // ---------- due instruments ----------

    [Fact]
    public async Task Instrument_GetDue_ReturnsEnabledInstrumentWithNoCooldown()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();

        var due = (await _instruments.GetDueAsync(DateTime.UtcNow)).ToList();

        due.Should().ContainSingle(i => i.Id == instrument.Id);
    }

    [Fact]
    public async Task Instrument_GetDue_ExcludesCooldownAndDisabled()
    {
        // Seed the provider only — SeedProviderAndInstrumentAsync would add an eligible
        // instrument of its own, defeating the "empty" assertion.
        var provider = new MarketProvider(
            Id: Guid.NewGuid(), Name: "eodhd", BaseUrl: "https://example.test",
            AuthHeader: null, RatePerMin: 20, RatePerDay: 20, RatePerMonth: null, Enabled: true);
        await _providers.InsertAsync(provider);

        var cooldownInstrument = new MarketInstrument(Guid.NewGuid(), "MSFT", "Microsoft", "stock", null, "US", "USD", provider.Id, "daily", true,
            NextAttemptAt: DateTime.UtcNow.AddHours(1));
        await _instruments.InsertAsync(cooldownInstrument);
        var disabledInstrument = new MarketInstrument(Guid.NewGuid(), "GOOG", "Alphabet", "stock", null, "US", "USD", provider.Id, "daily", false);
        await _instruments.InsertAsync(disabledInstrument);

        var due = (await _instruments.GetDueAsync(DateTime.UtcNow)).ToList();

        due.Should().BeEmpty();
    }

    // ---------- run lifecycle ----------

    [Fact]
    public async Task Run_OpenClose_RoundtripsStatusAndCounts()
    {
        var run = new MarketRun(Guid.NewGuid(), "collect", ToMicroseconds(DateTime.UtcNow), null, "running", 3, 0, "[]");
        await _runs.InsertAsync(run);

        var finishedAt = ToMicroseconds(DateTime.UtcNow.AddMinutes(2));
        await _runs.CompleteAsync(run.Id, finishedAt, "succeeded", 3, 2, "[{\"instrument\":\"AAPL\",\"error\":\"boom\"}]");

        var found = await _runs.GetByIdAsync(run.Id);
        found!.Status.Should().Be("succeeded");
        found.QuotesWritten.Should().Be(2);
        found.FinishedAt.Should().Be(finishedAt);
    }

    [Fact]
    public async Task Run_GetRecent_ReturnsNewestFirst()
    {
        await _runs.InsertAsync(new MarketRun(Guid.NewGuid(), "collect", ToMicroseconds(DateTime.UtcNow.AddMinutes(-5)), null, "running", 0, 0, "[]"));
        await _runs.InsertAsync(new MarketRun(Guid.NewGuid(), "collect", ToMicroseconds(DateTime.UtcNow), null, "running", 0, 0, "[]"));

        var recent = (await _runs.GetRecentAsync(10)).ToList();

        recent.Should().HaveCount(2);
        recent[0].StartedAt.Should().BeAfter(recent[1].StartedAt);
    }

    // ---------- article uniqueness ----------

    [Fact]
    public async Task Article_Insert_SameTopicLanguage_Throws()
    {
        var article = new MarketArticle(Guid.NewGuid(), "AAPL:2026-12-15", "fr", "Titre", "Corps", "draft", "gpt-oss-20b", "[]", "[]");
        await _articles.InsertAsync(article);

        var act = async () => await _articles.InsertAsync(new MarketArticle(Guid.NewGuid(), "AAPL:2026-12-15", "fr", "Titre2", "Corps2", "draft", "gpt-oss-20b", "[]", "[]"));

        await act.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task Article_Insert_SameTopicDifferentLanguage_KeepsBoth()
    {
        await _articles.InsertAsync(new MarketArticle(Guid.NewGuid(), "AAPL:2026-12-15", "fr", "Titre", "Corps", "draft", "gpt-oss-20b", "[]", "[]"));

        await _articles.InsertAsync(new MarketArticle(Guid.NewGuid(), "AAPL:2026-12-15", "en", "Title", "Body", "draft", "gpt-oss-20b", "[]", "[]"));

        var both = (await _articles.GetByTopicAsync("AAPL:2026-12-15")).ToList();
        both.Should().HaveCount(2);
        both.Select(a => a.Language).Should().BeEquivalentTo(["fr", "en"]);
    }

    [Fact]
    public async Task Article_SetStatus_Roundtrips()
    {
        var article = new MarketArticle(Guid.NewGuid(), "XAU:2026-12-15", "fr", "Or", "Corps", "draft", "gpt-oss-20b", "[]", "[]");
        await _articles.InsertAsync(article);

        var publishedAt = ToMicroseconds(DateTime.UtcNow);
        await _articles.SetStatusAsync(article.Id, "published", publishedAt);

        var found = await _articles.GetByIdAsync(article.Id);
        found!.Status.Should().Be("published");
        found.PublishedAt.Should().Be(publishedAt);
    }

    [Fact]
    public async Task Article_SetContent_RewritesTitleAndBody_LeavingTheRestIntact()
    {
        var article = new MarketArticle(
            Guid.NewGuid(), "XAU:2026-12-15", "fr", "Or", "<p>Corps</p>", "draft", "gpt-oss-20b",
            "[{\"symbol\":\"XAU\"}]", "[{\"source\":\"reuters\"}]");
        await _articles.InsertAsync(article);

        await _articles.SetContentAsync(article.Id, "Or: nouvelle direction", "<p>Corps réécrit</p>");

        var found = await _articles.GetByIdAsync(article.Id);
        found!.Title.Should().Be("Or: nouvelle direction");
        found.Body.Should().Be("<p>Corps réécrit</p>");
        // Provenance and identity must survive an admin edit untouched.
        found.TopicKey.Should().Be("XAU:2026-12-15");
        found.Language.Should().Be("fr");
        found.Model.Should().Be("gpt-oss-20b");
        found.Status.Should().Be("draft");
        // jsonb re-serialises on the way back, so compare parsed JSON, not the stored string.
        JsonNode.Parse(found.Instruments)!.ToJsonString().Should().Be("""[{"symbol":"XAU"}]""");
        JsonNode.Parse(found.NewsRefs)!.ToJsonString().Should().Be("""[{"source":"reuters"}]""");
        found.PublishedAt.Should().BeNull();
    }

    [Fact]
    public async Task Article_Marker_Roundtrips_AndSetRegeneratedClearsIt()
    {
        var article = new MarketArticle(
            Guid.NewGuid(), "XAU:2026-12-15", "fr", "Or", "<p>Corps</p>", "draft", "gpt-oss-20b",
            "[{\"symbol\":\"XAU\"}]", "[]");
        await _articles.InsertAsync(article);

        (await _articles.GetByIdAsync(article.Id))!.RegeneratingAt.Should().BeNull();

        var startedAt = ToMicroseconds(DateTime.UtcNow);
        await _articles.SetRegeneratingAsync(article.Id, startedAt);
        (await _articles.GetByIdAsync(article.Id))!.RegeneratingAt.Should().Be(startedAt);

        await _articles.SetRegeneratedAsync(
            article.Id, "Or: nouvelle direction", "<p>Corps réécrit</p>", "gpt-oss-20b",
            """[{"symbol":"XAU","name":"Gold"}]""", """[{"title":"Un titre","url":"https://n.test/1"}]""");

        var found = await _articles.GetByIdAsync(article.Id);
        found!.Title.Should().Be("Or: nouvelle direction");
        found.Body.Should().Be("<p>Corps réécrit</p>");
        // The rewrite carries its own provenance and clears the marker in the same statement.
        found.RegeneratingAt.Should().BeNull();
        // jsonb sorts object keys, so the round trip does not preserve the written order.
        JsonNode.Parse(found.Instruments)!.ToJsonString().Should().Be("""[{"name":"Gold","symbol":"XAU"}]""");
        JsonNode.Parse(found.NewsRefs)!.ToJsonString()
            .Should().Be("""[{"url":"https://n.test/1","title":"Un titre"}]""");
        // Identity and review state are not the rewrite's to touch.
        found.Status.Should().Be("draft");
        found.TopicKey.Should().Be("XAU:2026-12-15");
    }

    // ---------- collect pipeline (plan T3.4) ----------
    // Same fixture as the repository tests on purpose: the pipeline needs the real market_*
    // tables, and only the provider boundary is faked (no live HTTP, no In-Memory repo).

    private sealed class FakeDataProvider(string name, MarketQuote quote) : IMarketDataProvider
    {
        public string ProviderName => name;
        public int Calls { get; private set; }

        public Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(quote with { InstrumentId = instrumentId });
        }
    }

    private sealed class ThrottledDataProvider(string name) : IMarketDataProvider
    {
        public string ProviderName => name;

        public Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
            => Task.FromException<MarketQuote>(new MarketProviderException("429 Too Many Requests", TimeSpan.FromMinutes(30)));
    }

    private CollectMarketHandler BuildHandler(IMarketDataProvider provider)
    {
        var factory = Substitute.For<IMarketDataProviderFactory>();
        factory.Create(provider.ProviderName).Returns(provider);

        return new CollectMarketHandler(
            _providers, _instruments, _sources, _quotes, _usage, _runs, factory,
            Substitute.For<IPublishEndpoint>(), NullLogger<CollectMarketHandler>.Instance);
    }

    [Fact]
    public async Task Collect_RealHandler_PersistsQuotesAndClosesRun()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var quoteDate = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var provider = new FakeDataProvider("eodhd", new MarketQuote(
            Guid.NewGuid(), instrument.Id, quoteDate, 190m, 195m, 189m, 194.25m, 1000L, "USD", "eodhd", DateTime.UtcNow));
        var handler = BuildHandler(provider);

        var result = await handler.HandleAsync(new CollectMarketCommand(MaxParallelFetches: 1), CancellationToken.None);

        result.QuotesWritten.Should().Be(1);
        provider.Calls.Should().Be(1);

        var stored = (await _quotes.GetByInstrumentAsync(instrument.Id)).ToList();
        stored.Should().HaveCount(1);
        stored[0].Close.Should().Be(194.25m);
        stored[0].Provider.Should().Be("eodhd");

        var runs = (await _runs.GetRecentAsync(10)).ToList();
        runs.Should().HaveCount(1);
        runs[0].RunMode.Should().Be("collect");
        runs[0].Status.Should().Be("succeeded");
        runs[0].FinishedAt.Should().NotBeNull();
        runs[0].InstrumentsTotal.Should().Be(1);
        runs[0].QuotesWritten.Should().Be(1);

        var refreshed = await _instruments.GetByIdAsync(instrument.Id);
        refreshed!.LastFetchedAt.Should().NotBeNull();
        refreshed.NextAttemptAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Collect_RunTwice_SecondRunIsSkippedByCooldown_NoDuplicateQuoteRows()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var provider = new FakeDataProvider("eodhd", new MarketQuote(
            Guid.NewGuid(), instrument.Id, DateOnly.FromDateTime(DateTime.UtcNow.Date),
            null, null, null, 42m, null, null, "eodhd", DateTime.UtcNow));
        var handler = BuildHandler(provider);

        await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);
        await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        provider.Calls.Should().Be(1); // second run: next_attempt_at is 24h out, so not due
        (await _quotes.GetByInstrumentAsync(instrument.Id)).Should().HaveCount(1);

        var runs = (await _runs.GetRecentAsync(10)).ToList();
        runs.Should().HaveCount(2);
        runs.Select(r => r.QuotesWritten).Should().BeEquivalentTo([1, 0]);
    }

    [Fact]
    public async Task Collect_ThrottledProvider_PersistsCooldownAndFailedRun()
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var handler = BuildHandler(new ThrottledDataProvider("eodhd"));

        var before = DateTime.UtcNow;
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);
        var after = DateTime.UtcNow;

        result.QuotesWritten.Should().Be(0);
        (await _quotes.GetByInstrumentAsync(instrument.Id)).Should().BeEmpty();

        var refreshed = await _instruments.GetByIdAsync(instrument.Id);
        refreshed!.NextAttemptAt.Should().NotBeNull();
        refreshed.NextAttemptAt!.Value.Should().BeAfter(before.AddMinutes(29));
        refreshed.NextAttemptAt.Value.Should().BeBefore(after.AddMinutes(31));

        var run = (await _runs.GetRecentAsync(10)).Single();
        // One instrument, throttled, nothing written: the run failed rather than landing in part.
        run.Status.Should().Be("failed");
        run.Errors.Should().Contain("429");
        run.Errors.Should().Contain("AAPL");
    }

    [Fact]
    public async Task Collect_FailedCall_IsStillCountedAgainstTheProviderQuota()
    {
        // The point of market_provider_usage: a call that writes no quote must still be visible
        // to the quota gate, or a run of 404s looks like a free day.
        var (_, instrument) = await SeedProviderAndInstrumentAsync();
        var handler = BuildHandler(new ThrottledDataProvider("eodhd"));

        await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var provider = (await _providers.GetAllAsync()).Single(p => p.Name == "eodhd");
        (await _usage.CountCallsAsync(provider.Id, today, today)).Should().Be(1);
        (await _quotes.GetByInstrumentAsync(instrument.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Source_GetByInstrument_ReturnsTheChainInPositionOrder()
    {
        var (provider, instrument) = await SeedProviderAndInstrumentAsync("eodhd", "^GSPC");
        var fallback = new MarketProvider(Guid.NewGuid(), "yahoo", "https://query1.finance.yahoo.com", null, null, null, null, true);
        await _providers.InsertAsync(fallback);

        // Seeded, not administered: the chain is written by docker/seed-market.sql, so the test
        // inserts it the same way rather than widening the repository for a caller that does
        // not exist yet.
        await using (var conn = new NpgsqlConnection(ConnectionString))
        {
            await conn.OpenAsync();
            await conn.ExecuteAsync(
                "INSERT INTO market_instrument_source (instrument_id, provider_id, provider_symbol, position) VALUES (@InstrumentId, @ProviderId, @ProviderSymbol, @Position)",
                new { InstrumentId = instrument.Id, ProviderId = fallback.Id, ProviderSymbol = "^GSPC", Position = 1 });
            await conn.ExecuteAsync(
                "INSERT INTO market_instrument_source (instrument_id, provider_id, provider_symbol, position) VALUES (@InstrumentId, @ProviderId, @ProviderSymbol, @Position)",
                new { InstrumentId = instrument.Id, ProviderId = provider.Id, ProviderSymbol = "GSPC.INDX", Position = 0 });
        }

        var chain = (await _sources.GetByInstrumentAsync(instrument.Id)).ToList();

        chain.Should().HaveCount(2);
        chain[0].Position.Should().Be(0);
        chain[0].ProviderSymbol.Should().Be("GSPC.INDX");
        chain[1].ProviderSymbol.Should().Be("^GSPC");
    }

    [Fact]
    public async Task Usage_RecordCall_AccumulatesAndSumsAcrossDays()
    {
        var (provider, _) = await SeedProviderAndInstrumentAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var yesterday = today.AddDays(-1);

        await _usage.RecordCallAsync(provider.Id, today);
        await _usage.RecordCallAsync(provider.Id, today);
        await _usage.RecordCallAsync(provider.Id, yesterday);

        (await _usage.CountCallsAsync(provider.Id, today, today)).Should().Be(2);
        (await _usage.CountCallsAsync(provider.Id, yesterday.AddDays(-1), today)).Should().Be(3);
        (await _usage.CountCallsAsync(provider.Id, today.AddDays(-5), today.AddDays(-5))).Should().Be(0);
    }

    // ---------- rail subjects ----------
    //
    // The rail is one note per subject, carrying that subject's move on the session the note is
    // about. These run against a real postgres because the rules under test — grouping, the
    // threshold, the language-independent subject choice — are all SQL, not C#.

    /// <summary>
    /// A quoted subject: one instrument plus a close for every session listed, and a sentinel
    /// close before the first so that session's move is measurable too.
    /// </summary>
    private async Task<MarketInstrument> SeedSubjectAsync(string symbol, params (DateOnly Date, decimal Close)[] sessions)
    {
        var (_, instrument) = await SeedProviderAndInstrumentAsync("eodhd-" + symbol, symbol);

        await _quotes.UpsertAsync(new MarketQuote(
            Guid.NewGuid(), instrument.Id, new DateOnly(2020, 1, 2),
            1m, 1m, 1m, 100m, 1L, "USD", "eodhd", ToMicroseconds(DateTime.UtcNow)));

        foreach (var (date, close) in sessions)
        {
            await _quotes.UpsertAsync(new MarketQuote(
                Guid.NewGuid(), instrument.Id, date,
                1m, 1m, 1m, close, 1L, "USD", "eodhd", ToMicroseconds(DateTime.UtcNow)));
        }

        return instrument;
    }

    /// <summary>A published note in both languages for one session of one subject.</summary>
    private async Task SeedPublishedAsync(Guid instrumentId, string symbol, DateOnly session)
    {
        foreach (var language in new[] { "en", "fr" })
        {
            await _articles.InsertAsync(new MarketArticle(
                Guid.NewGuid(), $"{symbol}:{session:yyyy-MM-dd}", language,
                $"{symbol} {language}", "Corps", "published", "gpt-oss-20b", "[]", "[]"));
        }
    }

    [Fact]
    public async Task ArticleSubjects_TakesOneNotePerSubject_TheNewestSession()
    {
        // Three sessions for one ticker would otherwise take three of a five-row rail.
        var instrument = await SeedSubjectAsync("BZ.F",
            (new DateOnly(2026, 12, 23), 120m),
            (new DateOnly(2026, 12, 28), 90m),
            (new DateOnly(2026, 12, 29), 110m));

        await SeedPublishedAsync(instrument.Id, "BZ.F", new DateOnly(2026, 12, 23));
        await SeedPublishedAsync(instrument.Id, "BZ.F", new DateOnly(2026, 12, 28));
        await SeedPublishedAsync(instrument.Id, "BZ.F", new DateOnly(2026, 12, 29));

        var subjects = (await _articles.GetSubjectsAsync("en", 2m, 5)).ToList();

        subjects.Should().HaveCount(1);
        subjects[0].SessionDate.Should().Be(new DateOnly(2026, 12, 29));
        subjects[0].Symbol.Should().Be("BZ.F");
        // 110 against the 90 of the previous session.
        subjects[0].MovePct.Should().BeApproximately(22.222m, 0.01m);
    }

    [Fact]
    public async Task ArticleSubjects_DropsASubjectThatMovedLessThanTheThreshold()
    {
        var quiet = await SeedSubjectAsync("TTE.PA",
            (new DateOnly(2026, 12, 17), 100m),
            (new DateOnly(2026, 12, 18), 101m));   // +1%
        var loud = await SeedSubjectAsync("NVDA",
            (new DateOnly(2026, 12, 17), 100m),
            (new DateOnly(2026, 12, 18), 103m));   // +3%

        await SeedPublishedAsync(quiet.Id, "TTE.PA", new DateOnly(2026, 12, 18));
        await SeedPublishedAsync(loud.Id, "NVDA", new DateOnly(2026, 12, 18));

        var subjects = (await _articles.GetSubjectsAsync("en", 2m, 5)).ToList();

        subjects.Should().HaveCount(1);
        subjects[0].Symbol.Should().Be("NVDA");
    }

    [Fact]
    public async Task ArticleSubjects_ThresholdIsAbsolute_SoAFallQualifies()
    {
        var instrument = await SeedSubjectAsync("ASML.AS",
            (new DateOnly(2026, 12, 22), 1295.40m),
            (new DateOnly(2026, 12, 23), 1254m));  // -3.2%

        await SeedPublishedAsync(instrument.Id, "ASML.AS", new DateOnly(2026, 12, 23));

        var subjects = (await _articles.GetSubjectsAsync("en", 2m, 5)).ToList();

        subjects.Should().HaveCount(1);
        subjects[0].MovePct.Should().BeLessThan(0m);
    }

    /// <summary>
    /// The complaint this query exists to answer: the same subject in both languages, so the
    /// switcher changes the words and never which notes are listed.
    /// </summary>
    [Fact]
    public async Task ArticleSubjects_ListsTheSameSubjectsInEnglishAndFrench()
    {
        var nvda = await SeedSubjectAsync("NVDA",
            (new DateOnly(2026, 12, 17), 100m),
            (new DateOnly(2026, 12, 18), 111.75m));  // +11.75%
        var msft = await SeedSubjectAsync("MSFT",
            (new DateOnly(2026, 12, 17), 100m),
            (new DateOnly(2026, 12, 18), 104m));     // +4%
        var quiet = await SeedSubjectAsync("TTE.PA",
            (new DateOnly(2026, 12, 17), 100m),
            (new DateOnly(2026, 12, 18), 101m));     // +1%, dropped

        await SeedPublishedAsync(nvda.Id, "NVDA", new DateOnly(2026, 12, 18));
        await SeedPublishedAsync(msft.Id, "MSFT", new DateOnly(2026, 12, 18));
        await SeedPublishedAsync(quiet.Id, "TTE.PA", new DateOnly(2026, 12, 18));

        var en = (await _articles.GetSubjectsAsync("en", 2m, 5)).Select(s => s.Symbol).ToList();
        var fr = (await _articles.GetSubjectsAsync("fr", 2m, 5)).Select(s => s.Symbol).ToList();

        en.Should().BeEquivalentTo(["NVDA", "MSFT"]);
        fr.Should().BeEquivalentTo(en);
    }

    [Fact]
    public async Task ArticleSubjects_DropsASubjectWhoseMoveCannotBeMeasured()
    {
        // No close before the session: there is no previous close to differ against, so the move
        // is unknown and the subject cannot clear the bar.
        var (_, instrument) = await SeedProviderAndInstrumentAsync("eodhd-orphan", "ORPH");
        await _quotes.UpsertAsync(new MarketQuote(
            Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 18),
            1m, 1m, 1m, 500m, 1L, "USD", "eodhd", ToMicroseconds(DateTime.UtcNow)));
        await SeedPublishedAsync(instrument.Id, "ORPH", new DateOnly(2026, 12, 18));

        var subjects = (await _articles.GetSubjectsAsync("en", 2m, 5)).ToList();

        subjects.Should().BeEmpty();
    }

    [Fact]
    public async Task ArticleSubjects_ATickerOnTwoProviders_ListsTheNoteOnce()
    {
        // market_instrument is UNIQUE (provider_id, symbol), so the same ticker can exist twice.
        // An undeduplicated join would list the note once per provider.
        var (_, quoted) = await SeedProviderAndInstrumentAsync("eodhd-dup", "DUP");
        await SeedProviderAndInstrumentAsync("yahoo-dup", "DUP");   // same symbol, other provider

        await _quotes.UpsertAsync(new MarketQuote(
            Guid.NewGuid(), quoted.Id, new DateOnly(2020, 1, 2),
            1m, 1m, 1m, 100m, 1L, "USD", "eodhd", ToMicroseconds(DateTime.UtcNow)));
        await _quotes.UpsertAsync(new MarketQuote(
            Guid.NewGuid(), quoted.Id, new DateOnly(2026, 12, 18),
            1m, 1m, 1m, 130m, 1L, "USD", "eodhd", ToMicroseconds(DateTime.UtcNow)));
        await SeedPublishedAsync(quoted.Id, "DUP", new DateOnly(2026, 12, 18));

        var subjects = (await _articles.GetSubjectsAsync("en", 2m, 5)).ToList();

        subjects.Should().HaveCount(1);
    }
}