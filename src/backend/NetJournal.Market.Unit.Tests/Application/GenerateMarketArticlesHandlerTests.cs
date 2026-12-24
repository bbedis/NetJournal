using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.News;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using System.Text.Json;

namespace NetJournal.Market.Unit.Tests.Application;

// Phase 5 (T5.1) — the article pipeline is bounded and figure-disciplined:
//   1. candidates only when the target-date quote moved >= Market:Articles:MinChangePct;
//   2. one LLM pass per (topic, language), each written in its own language;
//   3. UNIQUE(topic_key, language) makes a re-run idempotent;
//   4. a figure the model invented is counted, not silently published;
//   5. one failing language never aborts the others.
public class GenerateMarketArticlesHandlerTests
{
    private static readonly DateOnly Target = new(2026, 12, 15);

    private static MarketInstrument Instrument(string symbol = "XAU", string kind = "commodity")
        => new(Guid.NewGuid(), symbol, symbol == "XAU" ? "Gold" : "Apple Inc.", kind,
            null, null, "USD", Guid.NewGuid(), "daily", true);

    private static MarketQuote Quote(MarketInstrument instrument, DateOnly date, decimal close)
        => new(Guid.NewGuid(), instrument.Id, date, null, null, null, close, null, "USD", "eodhd",
            new DateTime(date.Year, date.Month, date.Day, 18, 0, 0, DateTimeKind.Utc));

    // A generation run is only allowed to write when the model is handed at least one collected
    // article; every "writes" test therefore supplies one.
    private static List<Article> Headlines()
        => [Article.New("Un titre", "corps", "https://n.test/1", "Reuters", "rss")];

    private static IConfiguration Config(params string[] languages)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Market:Articles:Languages"] = languages.Length > 0 ? string.Join(',', languages) : null
        }).Build();

    private static (
        GenerateMarketArticlesHandler handler,
        IMarketArticleRepository articles,
        IMarketArticleWriter writer) Setup(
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

        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("gpt-oss-20b");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("TITRE: Or en hausse\nCorps de l'article. 191,4 dollars.");

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, writer, Config("fr", "en"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        return (handler, articles, writer);
    }

    // ---------- candidate selection ----------

    [Fact]
    public async Task BelowThreshold_WritesNothing()
    {
        var instrument = Instrument();
        var (handler, articles, writer) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 101m)); // +1 % < 2 %

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(0);
        result.ArticlesWritten.Should().Be(0);
        await writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await articles.DidNotReceive().InsertAsync(Arg.Any<MarketArticle>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoPreviousQuote_WritesNothing_RatherThanClaimingAMove()
    {
        var instrument = Instrument();
        var (handler, _, writer) = Setup(instrument, Quote(instrument, Target, 100m));

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(0);
        await writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoCollectedArticle_SkipsTheCandidateAndWritesNothing()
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
        var writer = Substitute.For<IMarketArticleWriter>();

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, writer, Config("fr"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(1);
        result.ArticlesWritten.Should().Be(0);
        await writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await articles.DidNotReceive().InsertAsync(Arg.Any<MarketArticle>(), Arg.Any<CancellationToken>());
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
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("gpt-oss-20b");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("TITRE: t\nCorps.");

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articles, news, writer, Config("fr"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance,
            external);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(1);
        result.ArticlesWritten.Should().Be(1);
        await external.Received(1).SearchAsync(
            Arg.Any<string>(), Arg.Any<DateTime?>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        await articles.Received(1).InsertAsync(Arg.Any<MarketArticle>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AboveThreshold_WritesOneDraftPerLanguage()
    {
        var instrument = Instrument();
        var (handler, articles, writer) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 187.5m),
            Quote(instrument, Target, 191.4m)); // +2.08 %

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(1);
        result.ArticlesWritten.Should().Be(2);

        await writer.Received(2).WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());

        var inserted = articles.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.InsertAsync))
            .Select(c => (MarketArticle)c.GetArguments()[0])
            .ToList();

        inserted.Should().HaveCount(2);
        inserted.Select(a => a.Language).Should().BeEquivalentTo(["fr", "en"]);
        inserted.Select(a => a.TopicKey).Should().OnlyContain(k => k == $"XAU:{Target:yyyy-MM-dd}");
        inserted.Select(a => a.Status).Should().OnlyContain(s => s == "draft");
        inserted.Select(a => a.Model).Should().OnlyContain(m => m == "gpt-oss-20b");
        inserted.Select(a => a.Title).Should().OnlyContain(t => t == "Or en hausse");
    }

    [Fact]
    public async Task commoditiesAndIndices_AreOrderedFirst()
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

        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("m");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("TITRE: t\nb");

        var articleRepo = Substitute.For<IMarketArticleRepository>();
        articleRepo.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>()).Returns(Headlines());

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articleRepo, news, writer, Config("fr"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.Candidates.Should().Be(2);

        // The commodity is written first despite the smaller move.
        var firstPrompt = writer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IMarketArticleWriter.WriteAsync))
            .Select(c => (string)c.GetArguments()[0])
            .First();
        firstPrompt.Should().Contain("Gold");
    }

    // ---------- idempotency ----------

    [Fact]
    public async Task ExistingTopicAndLanguage_IsSkipped()
    {
        var instrument = Instrument();
        var (handler, articles, writer) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 105m));

        articles.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([new MarketArticle(Guid.NewGuid(), $"XAU:{Target:yyyy-MM-dd}", "fr",
                "déjà", "corps", "draft", "m", "[]", "[]")]);

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.ArticlesWritten.Should().Be(1); // only EN — FR already exists
        await writer.Received(1).WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ---------- failure isolation ----------

    [Fact]
    public async Task OneFailingLanguage_DoesNotAbortTheOthers()
    {
        var instrument = Instrument();
        var (handler, articles, writer) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 105m));

        var calls = 0;
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                calls++;
                return calls == 1
                    ? Task.FromException<string>(new InvalidOperationException("LLM down"))
                    : Task.FromResult("TITRE: t\nb");
            });

        var result = await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        result.ArticlesWritten.Should().Be(1);
        await articles.Received(1).InsertAsync(Arg.Any<MarketArticle>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EveryLanguageFailing_Throws_SoTheCronJobExitsNonZero()
    {
        var instrument = Instrument();
        var (handler, _, writer) = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 105m));

        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<string>>(_ => throw new InvalidOperationException("LLM down"));

        var act = () => handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ---------- provenance ----------

    [Fact]
    public async Task HeadlinesAndFiguresAreCarriedIntoThePromptAndProvenance()
    {
        var instrument = Instrument();
        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)]);

        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync("Gold", Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>()).Returns(
            [Article.New("L'or atteint un record", "corps", "https://n.test/1", "Reuters", "rss")]);

        var articleRepo = Substitute.For<IMarketArticleRepository>();
        articleRepo.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        string? prompt = null;
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("m");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                prompt = (string)call[0];
                return Task.FromResult("TITRE: t\nb");
            });

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articleRepo, news, writer, Config("fr"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        // The prompt carries the real figures and the real headline — nothing else.
        prompt!.Should().Contain("L'or atteint un record");
        prompt.Should().Contain("100");
        prompt.Should().Contain("105");

        var inserted = articleRepo.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.InsertAsync))
            .Select(c => (MarketArticle)c.GetArguments()[0])
            .Single();

        JsonSerializer.Deserialize<JsonElement[]>(inserted.NewsRefs).Should().NotBeEmpty();
        JsonSerializer.Deserialize<JsonElement[]>(inserted.Instruments).Should().NotBeEmpty();
    }

    // Guards the wiring, not just the helper: the lookup above only passes because "Gold" is one
    // word, so it cannot tell the token from the legal name. This stubs the TOKEN for a two-word
    // name — a handler still searching "Apple Inc." gets nothing back and the prompt loses it.
    [Fact]
    public async Task MultiWordName_LooksUpTheDistinctiveToken_NotTheLegalName()
    {
        var instrument = Instrument("AAPL"); // name "Apple Inc."
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);

        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)]);

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync("Apple", Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>()).Returns(
            [Article.New("Apple hit an all-time high", "corps", "https://n.test/1", "Reuters", "rss")]);

        var articleRepo = Substitute.For<IMarketArticleRepository>();
        articleRepo.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        string? prompt = null;
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("m");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                prompt = (string)call[0];
                return Task.FromResult("TITRE: t\nb");
            });

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articleRepo, news, writer, Config("fr"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        prompt!.Should().Contain("Apple hit an all-time high");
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
    {
        GenerateMarketArticlesHandler.CountUntraceableNumbers(body, context).Should().Be(expected);
    }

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

    [Fact]
    public async Task ExcerptOfEachSource_ReachesThePrompt()
    {
        var instrument = Instrument();
        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)]);

        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync("Gold", Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>()).Returns(
            [Article.New("L'or atteint un record", "<p>La banque centrale a acheté 42 tonnes.</p>",
                "https://n.test/1", "Reuters", "rss")]);

        var articleRepo = Substitute.For<IMarketArticleRepository>();
        articleRepo.GetByTopicAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        string? prompt = null;
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("m");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                prompt = (string)call[0];
                return Task.FromResult("TITRE: t\nb");
            });

        var handler = new GenerateMarketArticlesHandler(
            instruments, quoteRepo, articleRepo, news, writer, Config("fr"),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<GenerateMarketArticlesHandler>.Instance);

        await handler.HandleAsync(new GenerateMarketArticlesCommand(), CancellationToken.None);

        // The title alone says a record was set; the body is what tells the model what happened.
        prompt!.Should().Contain("42 tonnes");
        // And it arrives as prose, not as the scraped markup it was collected in.
        prompt.Should().NotContain("<p>La banque");
    }
}