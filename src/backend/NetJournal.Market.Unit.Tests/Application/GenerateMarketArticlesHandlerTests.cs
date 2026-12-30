using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Market.Domain.Messages;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.News;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The daily pass is a PRODUCER: it selects candidates and publishes one MarketArticleRequested
// per (topic, language), then exits. The LLM pass, the traceability check and the row write all
// happen in the article consumers — covered by MarketArticleConsumerTests. What is asserted here
// is the dispatch contract:
//   1. candidates only when the target-date quote moved >= Market:Articles:MinChangePct;
//   2. a candidate with no collected article to explain the move is skipped, not queued;
//   3. a language that already has a row is not queued again;
//   4. commodities and indices are queued ahead of equities.
public class GenerateMarketArticlesHandlerTests
{
    private static readonly DateOnly Target = new(2026, 12, 15);

    private static MarketInstrument Instrument(string symbol = "XAU", string kind = "commodity")
        => new(Guid.NewGuid(), symbol, symbol == "XAU" ? "Gold" : "Apple Inc.", kind,
            null, null, "USD", Guid.NewGuid(), "daily", true);

    private static MarketQuote Quote(MarketInstrument instrument, DateOnly date, decimal close)
        => new(Guid.NewGuid(), instrument.Id, date, null, null, null, close, null, "USD", "eodhd",
            new DateTime(date.Year, date.Month, date.Day, 18, 0, 0, DateTimeKind.Utc));

    // A dispatch run is only allowed to queue when the model will be handed at least one
    // collected article; every "queues" test therefore supplies one.
    private static List<Article> Headlines()
        => [Article.New("Un titre", "corps", "https://n.test/1", "Reuters", "rss")];

    private static IConfiguration Config(params string[] languages)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Market:Articles:Languages"] = languages.Length > 0 ? string.Join(',', languages) : null
        }).Build();

    /// <summary>Everything the dispatcher published, in order.</summary>
    private static List<MarketArticleRequested> Published(IPublishEndpoint publisher)
    {
        var published = new List<MarketArticleRequested>();
        foreach (var call in publisher.ReceivedCalls())
        {
            if (call.GetMethodInfo().Name != nameof(IPublishEndpoint.Publish)) continue;
            if (call.GetArguments()[0] is MarketArticleRequested message) published.Add(message);
        }

        return published;
    }

    private static (
        GenerateMarketArticlesHandler handler,
        IMarketArticleRepository articles,
        IPublishEndpoint publisher) Setup(
            MarketInstrument instrument,
            params MarketQuote[] quotes)
    {
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);

        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(quotes);

        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns(Headlines());

        var publisher = Substitute.For<IPublishEndpoint>();

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, Config("fr", "en"),
            publisher,
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        return (handler, articles, publisher);
    }

    // ---------- candidate selection ----------

    [Fact]
    public async Task BelowThreshold_QueuesNothing()
    {
        var instrument = Instrument();
        var (handler, _, publisher) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 101m)); // +1 % < 2 %

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(0);
        result.Queued.Should().Be(0);
        Published(publisher).Should().BeEmpty();
    }

    [Fact]
    public async Task NoPreviousQuote_QueuesNothing_RatherThanClaimingAMove()
    {
        var instrument = Instrument();
        var (handler, _, publisher) = Setup(instrument, Quote(instrument, Target, 100m));

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(0);
        Published(publisher).Should().BeEmpty();
    }

    [Fact]
    public async Task NoCollectedArticle_SkipsTheCandidateAndQueuesNothing()
    {
        var instrument = Instrument();

        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 108m)]);
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns([]); // above the movement gate, but nothing collected to explain it
        var publisher = Substitute.For<IPublishEndpoint>();

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, Config("fr"),
            publisher,
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(1);
        result.Queued.Should().Be(0);
        result.Skipped.Should().Be(1);
        Published(publisher).Should().BeEmpty();
    }

    [Fact]
    public async Task EmptyLocalCorpus_FallsBackToTheExternalSource()
    {
        var instrument = Instrument();

        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 108m)]);
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns([]); // nothing collected locally
        var external = Substitute.For<INewsSource>();
        external.SearchAsync(Arg.Any<string>(), Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([Article.New("Le pétrole grimpe", "corps", "https://g.test/1", "Reuters", "gdelt")]);
        var publisher = Substitute.For<IPublishEndpoint>();

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, Config("fr"),
            publisher,
            NullLogger<GenerateMarketArticlesHandler>.Instance,
            external);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(1);
        result.Queued.Should().Be(1);
        await external.Received(1).SearchAsync(
            Arg.Any<string>(), Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AboveThreshold_QueuesOneMessagePerLanguage()
    {
        var instrument = Instrument();
        var (handler, _, publisher) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 187.5m),
            Quote(instrument, Target, 191.4m)); // +2.08 %

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(1);
        result.Queued.Should().Be(2);

        var queued = Published(publisher);
        queued.Select(m => m.Language).Should().BeEquivalentTo(["fr", "en"]);
        queued.Select(m => m.TopicKey).Should().OnlyContain(k => k == $"XAU:{Target:yyyy-MM-dd}");
        // A fresh draft: no row id, so the consumer inserts rather than overwrites.
        queued.Should().AllSatisfy(m => m.ArticleId.Should().BeNull());
    }

    [Fact]
    public async Task commoditiesAndIndices_AreQueuedFirst()
    {
        var gold = Instrument("XAU", "commodity");
        var apple = Instrument("AAPL", "stock");

        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([apple, gold]);

        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(apple.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(apple, Target.AddDays(-1), 100m), Quote(apple, Target, 108m)]); // +8 %
        quoteRepo.GetByInstrumentAsync(gold.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(gold, Target.AddDays(-1), 100m), Quote(gold, Target, 103m)]); // +3 %

        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>()).Returns(Headlines());

        var publisher = Substitute.For<IPublishEndpoint>();

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, Config("fr"),
            publisher,
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(2);

        // The commodity is queued first despite the smaller move.
        Published(publisher).First().TopicKey.Should().StartWith("XAU:");
    }

    // ---------- idempotency ----------

    [Fact]
    public async Task ExistingTopicAndLanguage_IsNotQueuedAgain()
    {
        var instrument = Instrument();
        var (handler, articles, publisher) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 105m));

        articles.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([new MarketArticle(Guid.NewGuid(), $"XAU:{Target:yyyy-MM-dd}", "fr",
                "déjà", "corps", "draft", "m", "[]", "[]")]);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Queued.Should().Be(1); // only EN — FR already exists
        Published(publisher).Select(m => m.Language).Should().ContainSingle().Which.Should().Be("en");
    }

    // ---------- pure helpers ----------

    // The lookup term is the distinctive word, never the legal name: headlines say "Apple", not
    // "Apple Inc.". Measured on the live corpus the old term matched zero rows for every equity
    // in the curated list. These are the names that list actually carries.
    [Theory]
    [InlineData("Apple Inc.", "Apple")]
    [InlineData("Microsoft Corp.", "Microsoft")]
    [InlineData("NVIDIA Corp.", "NVIDIA")]
    [InlineData("ASML Holding", "ASML")]
    [InlineData("Brent Crude", "Brent")]
    [InlineData("TotalEnergies", "TotalEnergies")]
    [InlineData("  DAX  ", "DAX")]
    public void HeadlineToken_IsTheDistinctiveWordNotTheLegalName(string name, string expected)
        => GenerateMarketArticlesHandler.HeadlineToken(name).Should().Be(expected);

    [Theory]
    [InlineData("TITRE: Mon titre\nCorps", "Mon titre", "Corps")]
    [InlineData("Première ligne\nCorps", "Première ligne", "Corps")]
    // Observed live in the T5.4 spike (gpt-oss-20b): the model wraps the marker in
    // markdown, drops the colon (fr), or uses the English "TITLE:" spelling.
    [InlineData("**TITRE**\nNVIDIA clôture à 137,77 USD\n\n**CHAPEAU**\nLe titre…",
        "NVIDIA clôture à 137,77 USD", "**CHAPEAU**\nLe titre…")]
    [InlineData("**TITLE:** NVIDIA Shares Rise 11.75 %\n\n**LEAD:** NVIDIA…",
        "NVIDIA Shares Rise 11.75 %", "**LEAD:** NVIDIA…")]
    // The article is an HTML fragment: <h1> is the title and leaves the body with it.
    [InlineData("<h1>NVIDIA clôt à 137,77 USD</h1>\n<p>Le titre a progressé.</p>",
        "NVIDIA clôt à 137,77 USD", "<p>Le titre a progressé.</p>")]
    [InlineData("<h1 id=\"t\">Nested <strong>markup</strong> in a title</h1><h2>Section</h2><p>Corps</p>",
        "Nested markup in a title", "<h2>Section</h2><p>Corps</p>")]
    public void SplitTitleAndBody_HandlesMarkerAndFallback(string text, string title, string body)
    {
        var (gotTitle, gotBody) = GenerateMarketArticlesHandler.SplitTitleAndBody(text);

        gotTitle.Should().Be(title);
        gotBody.Should().Be(body);
    }

    [Theory]
    [InlineData("Le cours est 191,4 dollars.", "191,4 dollars", 0)]
    [InlineData("Le cours est 191.4 dollars.", "191.4 dollars", 0)]
    [InlineData("Le cours est 999 dollars.", "191,4 dollars", 1)]
    // Markup is not prose: a digit that lives inside a tag is never a claim about the world.
    [InlineData("<p data-row=\"2\">Le cours est 191,4 dollars.</p>", "191,4 dollars", 0)]
    [InlineData("<p style=\"margin:0\">Le cours est 999 dollars.</p>", "191,4 dollars", 1)]
    public void CountUntraceableNumbers_FlagsFiguresAbsentFromContext(string body, string context, int expected)
        => GenerateMarketArticlesHandler.CountUntraceableNumbers(body, context).Should().Be(expected);

    // ---------- source excerpts ----------

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   \n  ", "")]
    // Markup is stripped and the body collapses to one line, so it reads as a single sentence
    // in the context block rather than a wall of scraped HTML.
    [InlineData("<p>Le cours\n  a bondi\tà 191,4 USD</p>", "Le cours a bondi à 191,4 USD")]
    public void Excerpt_CollapsesMarkupAndWhitespace(string? content, string expected)
        => GenerateMarketArticlesHandler.Excerpt(content).Should().Be(expected);

    [Fact]
    public void Excerpt_IsCutAtTheLimitAndMarkedTruncated()
    {
        var excerpt = GenerateMarketArticlesHandler.Excerpt(new string('x', 900));

        excerpt.Length.Should().Be(701); // 700 characters of body, then the ellipsis
        excerpt.Should().EndWith("…");
    }

    // The collected sources exist to explain the move, so the prompt has to ask for that: a note
    // that only recites the variation and lists headlines leaves the reader without the why.
    [Theory]
    [InlineData("fr", "Ce qui l'explique")]
    [InlineData("en", "What explains it")]
    public void ThePromptAsksForTheCauseOfTheMove(string language, string section)
    {
        var instrument = Instrument();
        var previous = Quote(instrument, Target.AddDays(-1), 100m);
        var current = Quote(instrument, Target, 108m);
        var candidate = new GenerateMarketArticlesHandler.Candidate(
            instrument, [previous, current], current, previous, 8m);

        var prompt = GenerateMarketArticlesHandler.BuildPrompt(
            language, candidate, Target, "SOURCES NETJOURNAL");

        prompt.Should().Contain(section);
        // Both languages must keep naming the source as the only licence to state a cause.
        prompt.Should().Contain("source");
    }
}