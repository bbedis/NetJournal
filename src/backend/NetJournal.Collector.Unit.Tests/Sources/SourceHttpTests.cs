using FluentAssertions;
using NetJournal.Collector.Infrastructure.Sources;

namespace NetJournal.Collector.Unit.Tests.Sources;

// The per-instance HttpClient carries the honest User-Agent (config-driven, default to a friendly
// mailto) so an upstream can rate-limit the collector fairly instead of blocking it as a scraper.
public class SourceHttpTests
{
    [Fact]
    public void Create_ShouldSetTheGivenUserAgent()
    {
        var http = SourceHttp.Create("MyAgent/1.0 (+mailto:test@example.com)");

        http.DefaultRequestHeaders.UserAgent.ToString().Should().Contain("MyAgent/1.0");
    }

    [Fact]
    public void Create_ShouldDefaultToHonestUserAgent()
    {
        var http = SourceHttp.Create();

        http.DefaultRequestHeaders.UserAgent.ToString().Should().Contain("NetJournal-Collector/1.0");
    }

    [Fact]
    public void Create_ShouldUseThirtySecondTimeout()
    {
        var http = SourceHttp.Create();

        http.Timeout.Should().Be(TimeSpan.FromSeconds(30));
    }
}
