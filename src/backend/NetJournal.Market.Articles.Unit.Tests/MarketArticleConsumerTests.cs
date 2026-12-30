using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Articles.Infrastructure.Messaging;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Market.Domain.Messages;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Market.Articles.Unit.Tests;

// The article consumers — the market half of the annotation shape. One message is one
// (topic, language), which is one LLM pass and one row. Asserted here:
//   1. a message with no row id inserts a fresh draft with full provenance;
//   2. a message carrying a row id rewrites that row and releases its in-flight marker;
//   3. a candidate no collected article explains is skipped, never written from market data alone;
//   4. a failed write never leaves a rewrite marked as in flight;
//   5. the prompt carries the real figures and the real headlines, and nothing invented.
public class MarketArticleConsumerTests
{
    private static readonly DateOnly Target = new(2026, 12, 15);

    private static MarketInstrument Instrument(string symbol = "XAU", string kind = "commodity")
        => new(Guid.NewGuid(), symbol, symbol == "XAU" ? "Gold" : "Apple Inc.", kind,
            null, null, "USD", Guid.NewGuid(), "daily", true);

    private static MarketQuote Quote(MarketInstrument instrument, DateOnly date, decimal close)
        => new(Guid.NewGuid(), instrument.Id, date, null, null, null, close, null, "USD", "eodhd",
            new DateTime(date.Year, date.Month, date.Day, 18, 0, 0, DateTimeKind.Utc));

    private static List<Article> Headlines()
        => [Article.New("L'or atteint un record", "<p>La banque centrale a acheté 42 tonnes.</p>",
            "https://n.test/1", "Reuters", "rss")];

    private static IConfiguration Config()
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Market:Articles:MinChangePct"] = "2"
        }).Build();

    private static ConsumeContext<MarketArticleRequested> Context(MarketArticleRequested message)
    {
        var context = Substitute.For<ConsumeContext<MarketArticleRequested>>();
        context.Message.Returns(message);
        context.CancellationToken.Returns(CancellationToken.None);
        return context;
    }

    private sealed class Harness
    {
        public required MarketArticleConsumer Consumer { get; init; }
        public required IMarketArticleRepository Articles { get; init; }
        public required IMarketArticleWriter Writer { get; init; }
    }

    private static Harness Setup(
        MarketInstrument instrument,
        params MarketQuote[] quotes)
    {
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);

        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(quotes);

        var articles = Substitute.For<IMarketArticleRepository>();

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns(Headlines());

        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("gpt-oss-20b");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("TITRE: Or en hausse\nCorps de l'article. 191,4 dollars.");

        return new Harness
        {
            Consumer = new MarketArticleConsumer(
                instruments, quoteRepo, articles, news, writer, Config(),
                Substitute.For<IPublishEndpoint>(),
                NullLogger<MarketArticleConsumer>.Instance),
            Articles = articles,
            Writer = writer,
        };
    }

    // ---------- fresh drafts ----------

    [Fact]
    public async Task WithoutARowId_InsertsOneDraft_WithProvenance()
    {
        var instrument = Instrument();
        var h = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 187.5m),
            Quote(instrument, Target, 191.4m)); // +2.08 %, above the 2 % gate

        await h.Consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr")));

        var inserted = CapturedInserts(h.Articles);
        inserted.Should().ContainSingle();
        inserted[0].TopicKey.Should().Be($"XAU:{Target:yyyy-MM-dd}");
        inserted[0].Language.Should().Be("fr");
        inserted[0].Status.Should().Be("draft");
        inserted[0].Model.Should().Be("gpt-oss-20b");
        inserted[0].Title.Should().Be("Or en hausse");

        // Provenance is written with the content, so the draft is traceable to its sources.
        JsonSerializer.Deserialize<JsonElement[]>(inserted[0].NewsRefs).Should().NotBeEmpty();
        JsonSerializer.Deserialize<JsonElement[]>(inserted[0].Instruments).Should().NotBeEmpty();
    }

    [Fact]
    public async Task BelowTheMovementGate_WritesNothing()
    {
        var instrument = Instrument();
        var h = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 101m)); // +1 % < the 2 % gate

        await h.Consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr")));

        CapturedInserts(h.Articles).Should().BeEmpty();
        await h.Writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NoCollectedArticle_SkipsRatherThanExplainingFromQuotesAlone()
    {
        var instrument = Instrument();
        var h = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 108m));

        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns([]);

        var articles = Substitute.For<IMarketArticleRepository>();
        var writer = Substitute.For<IMarketArticleWriter>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        var quoteRepo = Substitute.For<IMarketQuoteRepository>();
        quoteRepo.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 108m)]);

        var consumer = new MarketArticleConsumer(
            instruments, quoteRepo, articles, news, writer, Config(),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<MarketArticleConsumer>.Instance);

        await consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr")));

        CapturedInserts(articles).Should().BeEmpty();
        await writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ---------- rewrites ----------

    [Fact]
    public async Task WithARowId_RewritesThatRow_AndReleasesTheMarker()
    {
        var instrument = Instrument();
        var h = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 105m));
        var articleId = Guid.NewGuid();

        await h.Consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr", articleId)));

        await h.Articles.Received(1).SetRegeneratedAsync(
            articleId, "Or en hausse", Arg.Any<string>(), "gpt-oss-20b",
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());

        // A rewrite is an update, never a second draft for the same topic and language.
        CapturedInserts(h.Articles).Should().BeEmpty();
    }

    [Fact]
    public async Task ARewriteIgnoresTheMovementGate_BecauseTheArticleAlreadyQualified()
    {
        var instrument = Instrument();
        var h = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 100.5m)); // +0.5 %, below the gate

        await h.Consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr", Guid.NewGuid())));

        // The scheduled pass would have skipped this; the rewrite still runs.
        await h.Writer.Received(1).WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        CapturedInserts(h.Articles).Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedWrite_ClearsTheMarker_SoTheRowIsNeverStuck()
    {
        var instrument = Instrument();
        var h = Setup(instrument,
            Quote(instrument, Target.AddDays(-1), 100m),
            Quote(instrument, Target, 105m));
        var articleId = Guid.NewGuid();

        h.Writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<string>>(_ => throw new InvalidOperationException("LLM down"));

        await h.Consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr", articleId)));

        // A row left marked is a row the console can never rewrite.
        await h.Articles.Received(1).SetRegeneratingAsync(
            articleId, null, Arg.Any<CancellationToken>());
        await h.Articles.DidNotReceive().SetRegeneratedAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AnUnknownSymbol_WritesNothing_AndClearsNoMarker()
    {
        var h = Setup(Instrument(), Quote(Instrument(), Target, 100m));
        var articleId = Guid.NewGuid();

        await h.Consumer.Consume(Context(
            new MarketArticleRequested("NOPE:2026-12-15", "fr", articleId)));

        CapturedInserts(h.Articles).Should().BeEmpty();
        await h.Articles.DidNotReceive().SetRegeneratedAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ---------- what reaches the model ----------

    [Fact]
    public async Task HeadlinesAndFiguresAreCarriedIntoThePrompt()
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

        string? prompt = null;
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("m");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                prompt = (string)call[0];
                return Task.FromResult("TITRE: t\nb");
            });

        var consumer = new MarketArticleConsumer(
            instruments, quoteRepo, Substitute.For<IMarketArticleRepository>(), news, writer, Config(),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<MarketArticleConsumer>.Instance);

        await consumer.Consume(Context(
            new MarketArticleRequested($"XAU:{Target:yyyy-MM-dd}", "fr")));

        // The prompt carries the real figures, the real headline and the source body — the title
        // alone says a record was set, not that the central bank bought 42 tonnes.
        prompt!.Should().Contain("L'or atteint un record");
        prompt.Should().Contain("42 tonnes");
        prompt.Should().Contain("100");
        prompt.Should().Contain("105");
    }

    // Guards the wiring, not just the helper: a consumer still searching "Apple Inc." gets nothing
    // back and the prompt loses the source entirely.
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

        string? prompt = null;
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("m");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                prompt = (string)call[0];
                return Task.FromResult("TITRE: t\nb");
            });

        var consumer = new MarketArticleConsumer(
            instruments, quoteRepo, Substitute.For<IMarketArticleRepository>(), news, writer, Config(),
            Substitute.For<IPublishEndpoint>(),
            NullLogger<MarketArticleConsumer>.Instance);

        await consumer.Consume(Context(
            new MarketArticleRequested($"AAPL:{Target:yyyy-MM-dd}", "fr")));

        prompt!.Should().Contain("Apple hit an all-time high");
    }

    private static List<MarketArticle> CapturedInserts(IMarketArticleRepository articles)
    {
        var inserted = new List<MarketArticle>();
        foreach (var call in articles.ReceivedCalls())
        {
            if (call.GetMethodInfo().Name != nameof(IMarketArticleRepository.InsertAsync)) continue;
            if (call.GetArguments()[0] is MarketArticle article) inserted.Add(article);
        }

        return inserted;
    }
}