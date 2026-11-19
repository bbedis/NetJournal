using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Unit.Tests.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Collector.Unit.Tests.Sources;

// JSON reader keeps only the parse; the HTTP+state concerns live in the ConditionalFetcher.
public class ApiReaderTests
{
    private const string Json = """
        {"articles":[
          {"title":"A1","url":"http://x/1","description":"d1"},
          {"title":"A2","url":"http://x/2","description":"d2"},
          {"title":"A3","url":"http://x/3","description":"d3"}
        ]}
        """;

    private static ApiReader NewReader(FakeHttpHandler handler, ISourceCacheRepository cache)
    {
        var config = new SourceConfig("api", "http://x/api", 10);
        var fetcher = new ConditionalFetcher(new System.Net.Http.HttpClient(handler), cache, config, NullLogger<ConditionalFetcher>.Instance);
        return new ApiReader(config.Url, "X", config, fetcher);
    }

    [Fact]
    public async Task FetchAsync_200_ShouldParseArticles_AndRespectMaxItems()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var reader = NewReader(new FakeHttpHandler(FakeHttpHandler.Ok(Json)), cache);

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
