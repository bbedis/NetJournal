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
}
