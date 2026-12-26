using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Unit.Tests.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Collector.Unit.Tests.Sources;

// The four JSON fixtures below are the field names READ OFF THE LIVE APIS on 2026-12-20, trimmed
// to one article each. They are the reason the shapes are not guesses: a provider renaming a
// field breaks these before it silently empties the corpus.
public class NewsReaderTests
{
    // {"meta":{...},"data":[{...}]} — marketaux.com/documentation, confirmed live.
    private const string MarketauxJson = """
        {"meta":{"found":1},"data":[
          {"uuid":"u1","title":"T1","description":"D1","snippet":"S1","url":"http://x/1",
           "language":"en","published_at":"2026-12-19T13:00:00Z","source":"Reuters",
           "relevance_score":0.9,"entities":[{"symbol":"AAPL","name":"Apple Inc."}]}
        ]}
        """;

    // A ROOT ARRAY (not an object) — finnhub.io/docs/api/company-news, confirmed live.
    private const string FinnhubJson = """
        [{"category":"company news","datetime":1766149200,"headline":"H1","id":1,
          "image":"http://x/i","related":"AAPL","source":"Yahoo",
          "summary":"Su1","url":"http://x/1"}]
        """;

    // {"response":{"results":[{..., "fields":{"body":...}}]}} — Guardian /search, confirmed live.
    private const string GuardianJson = """
        {"response":{"status":"ok","total":1,"results":[
          {"id":"w/1","type":"article","webPublicationDate":"2026-12-19T14:06:14Z",
           "webTitle":"T1","webUrl":"http://x/1",
           "fields":{"trailText":"TRAIL","body":"BODY"}}]}}
        """;

    // {"status":...,"totalResults":N,"results":[{...}]} — newsdata.io, confirmed live. Note
    // "content" is the literal paid-plan notice on a free key, so it must NOT be read.
    private const string NewsDataJson = """
        {"status":"success","totalResults":1,"results":[
          {"article_id":"a1","link":"http://x/1","title":"T1",
           "description":"DESC","content":"ONLY AVAILABLE IN PAID PLANS",
           "pubDate":"2026-12-19 06:15:00","pubDateTZ":"UTC","source_name":"Dawn"}],
         "nextPage":null}
        """;

    private static ConditionalFetcher Fetcher(FakeHttpHandler handler, ISourceCacheRepository cache, SourceConfig config)
        => new(new System.Net.Http.HttpClient(handler), cache, config,
            NullLogger<ConditionalFetcher>.Instance);

    private static NewsReader Reader(string provider, NewsShape shape, FakeHttpHandler handler,
        ISourceCacheRepository cache, SourceConfig config)
        => new(provider, shape, "Configured", Fetcher(handler, cache, config));

    private static SourceConfig Config(string provider)
        => new("news", "http://x/api", 10, "Configured", Provider: provider);

    [Fact]
    public async Task Marketaux_ShouldParseTheLiveShape()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = Reader("marketaux",
            new NewsShape(["data"], "title", "url", ["snippet", "description"], "source", "published_at"),
            new FakeHttpHandler(FakeHttpHandler.Ok(MarketauxJson)), cache, Config("marketaux"));

        var articles = (await reader.FetchAsync(10)).ToList();

        articles.Should().HaveCount(1);
        articles[0].Title.Should().Be("T1");
        articles[0].Url.Should().Be("http://x/1");
        articles[0].Content.Should().Be("S1");           // snippet wins over description
        articles[0].SourceName.Should().Be("Reuters");  // the publisher, not the configured name
        articles[0].SourceType.Should().Be("news");
        articles[0].PublishedAt.Should().Be(new DateTime(2026, 12, 19, 13, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task Finnhub_ShouldParseARootArray_AndConvertUnixDate()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = Reader("finnhub",
            new NewsShape([], "headline", "url", ["summary"], "source", "datetime"),
            new FakeHttpHandler(FakeHttpHandler.Ok(FinnhubJson)), cache, Config("finnhub"));

        var articles = (await reader.FetchAsync(10)).ToList();

        articles.Should().HaveCount(1);
        articles[0].Title.Should().Be("H1");
        articles[0].Content.Should().Be("Su1");
        // unix seconds -> UTC instant
        articles[0].PublishedAt.Should().Be(
            DateTimeOffset.FromUnixTimeSeconds(1766149200).UtcDateTime);
    }

    [Fact]
    public async Task Guardian_ShouldReadTheNestedFieldsBody_PreferingItOverTrailText()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = Reader("guardian",
            new NewsShape(["response", "results"], "webTitle", "webUrl", ["fields.body", "fields.trailText"]),
            new FakeHttpHandler(FakeHttpHandler.Ok(GuardianJson)), cache, Config("guardian"));

        var articles = (await reader.FetchAsync(10)).ToList();

        articles.Should().HaveCount(1);
        articles[0].Title.Should().Be("T1");
        articles[0].Url.Should().Be("http://x/1");
        articles[0].Content.Should().Be("BODY");
    }

    [Fact]
    public async Task NewsData_ShouldNotStoreThePaidPlanNoticeAsTheBody()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = Reader("newsdata",
            new NewsShape(["results"], "title", "link", ["description"], "source_name", "pubDate"),
            new FakeHttpHandler(FakeHttpHandler.Ok(NewsDataJson)), cache, Config("newsdata"));

        var articles = (await reader.FetchAsync(10)).ToList();

        articles[0].Content.Should().Be("DESC");
        articles[0].Content.Should().NotContain("PAID PLANS");
        // "2026-12-19 06:15:00" carries no zone; the naive parse must survive.
        articles[0].PublishedAt.Should().Be(new DateTime(2026, 12, 19, 6, 15, 0));
    }

    // A broken parser and a quiet day look identical from outside. An unmatched shape must throw.
    [Fact]
    public async Task UnexpectedShape_ShouldThrow_NotReturnEmpty()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = Reader("marketaux",
            new NewsShape(["nope"], "title", "url", ["snippet"]),
            new FakeHttpHandler(FakeHttpHandler.Ok(MarketauxJson)), cache, Config("marketaux"));

        var act = () => reader.FetchAsync(10);

        await act.Should().ThrowAsync<InvalidDataException>();
    }

    // The credential must ride on the request only: config.Url is the source_cache key, so a key
    // in it would be persisted to Postgres and printed in every log line.
    [Fact]
    public async Task Key_ShouldReachTheRequest_ButNeverTheCacheKey()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok(MarketauxJson));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MARKETAUX_API_KEY"] = "secret" })
            .Build();

        // The factory is mandatory here: without it the builder builds a REAL HttpClient and this
        // test leaves the machine (30s timeout x retries, then an empty Requests list).
        var builder = new NewsReaderBuilder(config, cache, NullLoggerFactory.Instance,
            _ => new System.Net.Http.HttpClient(handler));
        var reader = builder.Build(new SourceConfig("news", "http://x/api?symbols=AAPL", 10,
            "Configured", Provider: "marketaux"));

        await reader.FetchAsync(10);

        handler.Requests.Single().RequestUri!.Query.Should().Contain("api_token=secret");
        await cache.Received(1).GetAsync("http://x/api?symbols=AAPL", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void UnknownProvider_ShouldThrow()
    {
        var builder = new NewsReaderBuilder(new ConfigurationBuilder().Build(),
            Substitute.For<ISourceCacheRepository>(), NullLoggerFactory.Instance);

        var act = () => builder.Build(new SourceConfig("news", "http://x/api", 10, Provider: "gdelt"));

        act.Should().Throw<ArgumentException>();
    }

    // A missing key would otherwise surface as a provider 401 — worth naming the env var instead.
    [Fact]
    public void MissingKey_ShouldThrowNamingTheEnvVar()
    {
        var builder = new NewsReaderBuilder(new ConfigurationBuilder().Build(),
            Substitute.For<ISourceCacheRepository>(), NullLoggerFactory.Instance);

        var act = () => builder.Build(new SourceConfig("news", "http://x/api", 10, Provider: "guardian"));

        act.Should().Throw<InvalidOperationException>().WithMessage("*GUARDIAN_API_KEY*");
    }

    // {"status":"ok","news":[{...}]} — currentsapi.services, confirmed live 2026-12-26 via a
    // Bearer header. "published" is "YYYY-MM-DD HH:MM:SS +0000"; there is NO source field.
    private const string CurrentsApiJson =
        """{"status":"ok","page":1,"news":[{"title":"T","description":"D","url":"http://u/1","published":"2026-12-26 13:06:16 +0000"}]}""";

    // A header provider must get its key in the HEADER and the URL must stay bare. Both halves are
    // asserted: a header alone still leaks if the URL were keyed too, and a keyed URL alone would
    // make this provider answer 401 — the failure that prompted the auth split.
    [Fact]
    public async Task BearerProvider_ShouldSendTheKeyAsAHeader_AndLeaveTheUrlBare()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok(CurrentsApiJson));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["CURRENTSAPI_API_KEY"] = "secret" })
            .Build();

        var builder = new NewsReaderBuilder(config, cache, NullLoggerFactory.Instance,
            _ => new System.Net.Http.HttpClient(handler));
        var reader = builder.Build(new SourceConfig("news", "https://x/latest-news?language=en", 10,
            "Configured", Provider: "currentsapi"));

        await reader.FetchAsync(10);

        var request = handler.Requests.Single();
        request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        request.Headers.Authorization!.Parameter.Should().Be("secret");
        request.RequestUri!.Query.Should().NotContain("secret");
        // The cache key stays the bare URL — the credential must never reach source_cache.
        await cache.Received(1).GetAsync("https://x/latest-news?language=en", Arg.Any<CancellationToken>());
    }
}