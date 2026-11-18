using System.Net;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using NetJournal.Annotator.Infrastructure.Fetching;

namespace NetJournal.Annotator.Unit.Tests;

public class HtmlArticleBodyFetcherTests
{
    // ── Clean() — pure HTML → text reduction, no HTTP ─────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html></html>")]
    public void Clean_ShouldReturnEmpty_ForNoContent(string html)
        => HtmlArticleBodyFetcher.Clean(html).Should().Be("");

    [Fact]
    public void Clean_ShouldKeepArticleBody_AndDropNavScriptFooter()
    {
        var html = """
        <html><body>
          <nav>Home News Sports</nav>
          <script>var x = 1;</script>
          <article>
            <h1>Headline</h1>
            <p>ACME Corp reported growth in Paris, France.</p>
          </article>
          <footer>&copy; 2026 BNP</footer>
        </body></html>
        """;

        var text = HtmlArticleBodyFetcher.Clean(html);

        text.Should().Contain("ACME Corp reported growth in Paris, France.");
        text.Should().NotContain("Home News Sports");
        text.Should().NotContain("var x = 1");
        text.Should().NotContain("2026 BNP");
    }

    [Fact]
    public void Clean_ShouldUseMain_WhenNoArticle()
    {
        var html = "<html><body><nav>Menu</nav><main><p>Body in main.</p></main></body></html>";

        var text = HtmlArticleBodyFetcher.Clean(html);

        text.Should().Contain("Body in main.");
        text.Should().NotContain("Menu");
    }

    [Fact]
    public void Clean_ShouldJoinParagraphs_WhenNoArticleOrMain()
    {
        var html = "<html><body><div><p>First para.</p><p>Second para.</p></div></body></html>";

        var text = HtmlArticleBodyFetcher.Clean(html);

        text.Should().Contain("First para.");
        text.Should().Contain("Second para.");
    }

    [Fact]
    public void Clean_ShouldCollapseWhitespace()
    {
        var html = "<html><body><article><p>   a    b   c  </p></article></body></html>";

        var text = HtmlArticleBodyFetcher.Clean(html);

        text.Should().Be("a b c");
    }

    // ── FetchAndCleanAsync — HTTP path ────────────────────────────────────────────

    [Fact]
    public async Task FetchAndCleanAsync_ShouldCleanTheFetchedPage()
    {
        var fetcher = new HtmlArticleBodyFetcher(new HttpClient(new StubHandler("<article><p>Real body.</p></article>")));

        var text = await fetcher.FetchAndCleanAsync("https://example.com/a");

        text.Should().Contain("Real body.");
    }

    [Fact]
    public async Task FetchAndCleanAsync_ShouldThrow_OnHttpFailure_SoCallerCanRetry()
    {
        var fetcher = new HtmlArticleBodyFetcher(new HttpClient(new StubHandler("", HttpStatusCode.InternalServerError)));

        var act = () => fetcher.FetchAndCleanAsync("https://example.com/a");

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    // Fixed-response handler: serves an HTML body (status OK), or a fixed status for the failure case.
    private sealed class StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/html")
            });
    }
}
