using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Infrastructure.News;
using System.Net;
using System.Text;

namespace NetJournal.Market.Unit.Tests.Infrastructure.News;

// GDELT is the only external leg of the market news context, so its failure modes are the ones
// that matter: a dead provider or a malformed body must look like "no sources" (skip), never
// like an exception that escapes into the article pipeline.
public class GdeltNewsSourceTests
{
    private sealed class StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? LastUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastUrl = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static (GdeltNewsSource source, StubHandler handler) Source(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new StubHandler(body, status);
        return (new GdeltNewsSource(
            new ConfigurationBuilder().Build(),
            NullLogger<GdeltNewsSource>.Instance,
            new HttpClient(handler)), handler);
    }

    [Fact]
    public async Task MapsArticlesAndCarriesTheSeenDate()
    {
        var (source, _) = Source(
            """{"articles":[{"title":"Or en hausse","url":"https://g.test/1","source":"Reuters","seendate":"20261218T120000Z"}]}""");

        var results = (await source.SearchAsync("gold", null, 5)).ToList();

        results.Should().HaveCount(1);
        results[0].Title.Should().Be("Or en hausse");
        results[0].Url.Should().Be("https://g.test/1");
        results[0].SourceName.Should().Be("Reuters");
        results[0].SourceType.Should().Be("gdelt");
        results[0].PublishedAt.Should().Be(new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task TheSeenDateBecomesTheTimespanAndTheLimitTheMaxRecords()
    {
        var (source, handler) = Source("""{"articles":[]}""");

        await source.SearchAsync("gold", new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc), 5);

        handler.LastUrl.Should().NotBeNull();
        handler.LastUrl!.Should().Contain("query=gold");
        handler.LastUrl.Should().Contain("maxrecords=5");
        handler.LastUrl.Should().Contain("timespan=20261215000000");
    }

    [Fact]
    public async Task AnEntryWithoutTitleOrUrlIsDropped()
    {
        var (source, _) = Source(
            """{"articles":[{"url":"https://g.test/1"},{"title":"Sans url"}]}""");

        (await source.SearchAsync("gold", null, 5)).Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedResponseYieldsNoSourcesRatherThanThrowing()
    {
        var (source, _) = Source("rate limited", HttpStatusCode.ServiceUnavailable);

        var results = await source.SearchAsync("gold", null, 5);

        results.Should().BeEmpty();
    }

    [Fact]
    public async Task AWellFormedBodyWithoutArticlesYieldsNothing()
    {
        var (source, _) = Source("""{"someOtherShape":1}""");

        (await source.SearchAsync("gold", null, 5)).Should().BeEmpty();
    }
}