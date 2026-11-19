using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Unit.Tests.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Collector.Unit.Tests.Sources;

// HTML scraper keeps only the parse (+ anti-bot jitter); the HTTP+state concerns live in the
// ConditionalFetcher.
public class ScraperTests
{
    private const string Html = """
        <html><body>
        <nav>Home</nav>
        <a href="http://x/article/1">A1</a>
        <a href="http://x/article/2">A2</a>
        <a href="http://x/article/1">dup</a>
        </body></html>
        """;

    private static Scraper NewScraper(FakeHttpHandler handler, ISourceCacheRepository cache)
    {
        var config = new SourceConfig("scraper", "http://x", 10);
        var fetcher = new ConditionalFetcher(new System.Net.Http.HttpClient(handler), cache, config, NullLogger<ConditionalFetcher>.Instance);
        return new Scraper(config.Url, "X", config, fetcher);
    }

    [Fact]
    public async Task FetchAsync_200_ShouldScrapeUniqueArticles()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var scraper = NewScraper(new FakeHttpHandler(FakeHttpHandler.Ok(Html)), cache);

        var articles = await scraper.FetchAsync(10);

        // 3 links, 1 duplicate href -> 2 unique.
        articles.Should().HaveCount(2);
        articles.Should().OnlyContain(a => a.Url.StartsWith("http://x/article/", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolveJitter_ShouldBeWithinTwoToFiveSeconds()
    {
        // Anti-bot jitter range, checked without waiting the real delay.
        for (var i = 0; i < 100; i++)
        {
            var jitter = Scraper.ResolveJitter();
            jitter.TotalSeconds.Should().BeInRange(2, 5);
        }
    }
}
