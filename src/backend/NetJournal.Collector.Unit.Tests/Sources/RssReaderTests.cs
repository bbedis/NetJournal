using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Unit.Tests.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Collector.Unit.Tests.Sources;

// The reader keeps only the XML parse; the conditional GET / cooldown / 5 MiB guard / User-Agent
// live in the injected ConditionalFetcher. These tests pin the reader's parse + "empty on
// non-Content" contract.
public class RssReaderTests
{
    private const string Feed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0"><channel><title>Test</title>
        <item><title>A1</title><link>http://x/1</link><description>d1</description><pubDate>2020-01-01T00:00:00Z</pubDate></item>
        <item><title>A2</title><link>http://x/2</link><description>d2</description><pubDate>2020-01-02T00:00:00Z</pubDate></item>
        <item><title>A3</title><link>http://x/3</link><description>d3</description><pubDate>2020-01-03T00:00:00Z</pubDate></item>
        </channel></rss>
        """;

    private static RssReader NewReader(FakeHttpHandler handler, ISourceCacheRepository cache)
    {
        var config = new SourceConfig("rss", "http://x/feed", 10);
        var fetcher = new ConditionalFetcher(new System.Net.Http.HttpClient(handler), cache, config, NullLogger<ConditionalFetcher>.Instance);
        return new RssReader(config.Url, "X", config, fetcher);
    }

    [Fact]
    public async Task FetchAsync_200_ShouldParseArticles_AndRespectMaxItems()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.Ok(Feed)), cache);

        var articles = await reader.FetchAsync(2);

        articles.Should().HaveCount(2); // Take(2) of 3 items
    }

    [Fact]
    public async Task FetchAsync_304_ShouldReturnEmpty()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.NotModified()), cache);

        var articles = await reader.FetchAsync(10);

        articles.Should().BeEmpty();
    }

    // Regression guard: the built-in System.ServiceModel.Syndication parser accepted only the
    // "GMT"/"Z" pubDate time designators, so real French/US feeds ("UTC", "+0200", "-0500") threw
    // XmlException and silently yielded 0 articles. The reader now parses via CodeHollow.FeedReader
    // (handles those designators) and stamps the parsed instant Kind=Utc, so the value stored in
    // PublishedAt is the correct UTC instant.

    private static string Rss(params (string title, string link, string pubDate)[] items)
        => $"""<?xml version="1.0" encoding="UTF-8"?><rss version="2.0"><channel><title>T</title>{string.Concat(items.Select(i => $"<item><title>{i.title}</title><link>{i.link}</link><pubDate>{i.pubDate}</pubDate><description>d</description></item>"))}</channel></rss>""";

    [Fact]
    public async Task FetchAsync_200_Rfc1123Utc_ShouldParseCorrectUtc()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var feed = Rss(("A", "http://x/1", "Sun, 19 Nov 2023 12:30:00 UTC"));
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.Ok(feed)), cache);

        var articles = await reader.FetchAsync(10);

        articles.Should().HaveCount(1);
        articles.Single().PublishedAt.Should().Be(new DateTime(2023, 11, 19, 12, 30, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task FetchAsync_200_Rfc1123PositiveOffset_ShouldConvertToUtc()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var feed = Rss(("A", "http://x/1", "Mon, 01 Jan 2020 00:00:00 +0200"));
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.Ok(feed)), cache);

        var articles = await reader.FetchAsync(10);

        articles.Should().HaveCount(1);
        // 00:00 +0200 == 22:00 UTC the previous day.
        articles.Single().PublishedAt.Should().Be(new DateTime(2019, 12, 31, 22, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task FetchAsync_200_Rfc1123NegativeOffset_ShouldConvertToUtc()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var feed = Rss(("A", "http://x/1", "Tue, 15 Nov 2023 09:15:30 -0500"));
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.Ok(feed)), cache);

        var articles = await reader.FetchAsync(10);

        articles.Should().HaveCount(1);
        // 09:15:30 -0500 == 14:15:30 UTC.
        articles.Single().PublishedAt.Should().Be(new DateTime(2023, 11, 15, 14, 15, 30, DateTimeKind.Utc));
    }

    [Fact]
    public async Task FetchAsync_200_MixedRealFeedFormats_ShouldParseEveryItem()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var feed = Rss(
            ("utc", "http://x/1", "Sun, 19 Nov 2023 12:30:00 UTC"),
            ("paris", "http://x/2", "Mon, 01 Jan 2020 00:00:00 +0200"),
            ("us", "http://x/3", "Tue, 15 Nov 2023 09:15:30 -0500"),
            ("gmt", "http://x/4", "Wed, 21 Oct 2015 07:28:00 GMT"),
            ("iso", "http://x/5", "2020-01-01T00:00:00Z"));
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.Ok(feed)), cache);

        var articles = (await reader.FetchAsync(10)).ToList();

        articles.Should().HaveCount(5);
        var byUrl = articles.ToDictionary(a => a.Url);
        byUrl["http://x/1"].PublishedAt.Should().Be(new DateTime(2023, 11, 19, 12, 30, 0, DateTimeKind.Utc));
        byUrl["http://x/2"].PublishedAt.Should().Be(new DateTime(2019, 12, 31, 22, 0, 0, DateTimeKind.Utc));
        byUrl["http://x/3"].PublishedAt.Should().Be(new DateTime(2023, 11, 15, 14, 15, 30, DateTimeKind.Utc));
        byUrl["http://x/4"].PublishedAt.Should().Be(new DateTime(2015, 10, 21, 7, 28, 0, DateTimeKind.Utc));
        byUrl["http://x/5"].PublishedAt.Should().Be(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }
}
