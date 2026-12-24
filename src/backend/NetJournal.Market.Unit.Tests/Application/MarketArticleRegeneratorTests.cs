using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Market.Domain.Messages;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The half of "Regenerate" that runs after the request has answered. It must never throw out of
// Start (a fire-and-forget task has nobody to catch it) and must always clear the row's marker,
// whatever the pass did — a row left marked is a row the console can never rewrite again.
public class MarketArticleRegeneratorTests
{
    private static readonly DateOnly Target = new(2026, 12, 17);

    private static MarketArticle Draft(string topicKey = "XAU:2026-12-17")
        => new(Guid.NewGuid(), topicKey, "fr", "Ancien titre", "<p>Ancien corps</p>", "draft",
            "gpt-oss-20b", "[]", "[]");

    private static MarketInstrument Gold()
        => new(Guid.NewGuid(), "XAU", "Gold", "commodity", null, null, "USD",
            Guid.NewGuid(), "daily", true);

    private static MarketQuote Quote(MarketInstrument instrument, DateOnly date, decimal close)
        => new(Guid.NewGuid(), instrument.Id, date, close, close, close, close, 1_000, "USD",
            "test", DateTime.UtcNow);

    // A rewrite is only allowed to run when the model is handed at least one collected article.
    private static List<Article> Headlines()
        => [Article.New("L'or atteint un record", "La banque centrale a acheté 42 tonnes.",
            "https://n.test/1", "Reuters", "rss")];

    private record Harness(
        MarketArticleRegenerator Regenerator,
        IMarketArticleRepository Articles,
        IMarketArticleWriter Writer,
        IPublishEndpoint Publisher);

    private static Harness Setup(
        MarketArticle article,
        MarketInstrument instrument,
        List<MarketQuote> history,
        List<Article> headlines)
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        var quotes = Substitute.For<IMarketQuoteRepository>();
        quotes.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(history);
        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(instrument.Name, Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns(headlines);
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.Model.Returns("gpt-oss-20b");
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("<h1>Nouveau titre</h1><p>Nouveau corps</p>");

        var publisher = Substitute.For<IPublishEndpoint>();

        return new Harness(new MarketArticleRegenerator(
            instruments, quotes, articles, news, writer, publisher,
            NullLogger<MarketArticleRegenerator>.Instance), articles, writer, publisher);
    }

    /// <summary>Start is fire-and-forget, so the tests wait for the marker to clear.</summary>
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(10);

        condition().Should().BeTrue("the background pass did not finish in time");
    }

    [Fact]
    public async Task RewriteCarriesNewContentAndNewProvenance()
    {
        var article = Draft();
        var instrument = Gold();
        var (regenerator, articles, _, _) = Setup(article, instrument,
            [Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)],
            [Article.New("L'or atteint un record", "La banque centrale a acheté 42 tonnes.",
                "https://n.test/1", "Reuters", "rss")]);

        regenerator.Start(article);

        await Until(() => articles.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.SetRegeneratedAsync)));

        // Both provenance columns are written lower-case, so one convention reaches the data.
        // The apostrophe is \u0027-escaped by the default encoder, so the title is matched on
        // the part without it.
        await articles.Received(1).SetRegeneratedAsync(
            article.Id,
            "Nouveau titre",
            "<p>Nouveau corps</p>",
            "gpt-oss-20b",
            "[{\"symbol\":\"XAU\",\"name\":\"Gold\"}]",
            Arg.Is<string>(j => j.Contains("\"title\"") &&
                                j.Contains("or atteint un record") &&
                                j.Contains("https://n.test/1")),
            Arg.Any<CancellationToken>());

        // The marker is cleared once the content is in.
        await articles.Received(1).SetRegeneratingAsync(
            article.Id, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ThePromptIsBuiltFromDataReadNow()
    {
        var article = Draft();
        var instrument = Gold();
        var (regenerator, _, writer, _) = Setup(article, instrument,
            [Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)],
            [Article.New("L'or atteint un record", "La banque centrale a acheté 42 tonnes.",
                "https://n.test/1", "Reuters", "rss")]);

        regenerator.Start(article);
        await Until(() => writer.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleWriter.WriteAsync)));

        var prompt = writer.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IMarketArticleWriter.WriteAsync))
            .Select(c => (string)c.GetArguments()[0])
            .Single();

        // Fresh market data and fresh sources — not the text being replaced.
        prompt.Should().NotContain("Ancien");
        prompt.Should().Contain("105");
        prompt.Should().Contain("42 tonnes");
    }

    [Fact]
    public async Task SmallOrFlatMove_StillRewrites()
    {
        var article = Draft();
        var instrument = Gold();
        // +0.1 % — under the 2 % gate the daily pass applies, yet this article exists.
        var (regenerator, articles, _, _) = Setup(article, instrument,
            [Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 100.1m)], Headlines());

        regenerator.Start(article);

        await Until(() => articles.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.SetRegeneratedAsync)));
    }

    [Fact]
    public async Task NoCollectedArticle_CancelsTheRewriteButAnnouncesIt()
    {
        var article = Draft();
        var instrument = Gold();
        var (regenerator, articles, writer, publisher) = Setup(article, instrument,
            [Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)], []);

        regenerator.Start(article);

        // The marker clears so the row is never left stuck, the content is NOT rewritten,
        // and the console is told so it can drop the regenerating state.
        await Until(() => articles.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.SetRegeneratingAsync)));

        await articles.DidNotReceive().SetRegeneratedAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await publisher.Received(1).Publish(
            Arg.Is<MarketChangedMessage>(m => m.Source == MarketChanges.Regenerated),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("not-a-topic-key")]
    [InlineData("ZZZ:2026-12-17")]   // symbol no longer curated
    public async Task UnusableTopicKey_ClearsTheMarkerAndDoesNotThrow(string topicKey)
    {
        var article = Draft(topicKey: topicKey);
        var (regenerator, articles, writer, _) = Setup(article, Gold(), [], []);

        regenerator.Start(article);

        await Until(() => articles.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.SetRegeneratingAsync)));

        await writer.DidNotReceive().WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FailedLLMPass_ClearsTheMarkerAndDoesNotThrow()
    {
        var article = Draft();
        var instrument = Gold();

        var articles = Substitute.For<IMarketArticleRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        var quotes = Substitute.For<IMarketQuoteRepository>();
        quotes.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)]);
        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns(Headlines());
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new HttpRequestException("LM Studio is down"));

        var regenerator = new MarketArticleRegenerator(
            instruments, quotes, articles, news, writer,
            Substitute.For<IPublishEndpoint>(),
            NullLogger<MarketArticleRegenerator>.Instance);

        regenerator.Start(article);

        await Until(() => articles.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.SetRegeneratingAsync)));

        await articles.DidNotReceive().SetRegeneratedAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    // ---------- the announce leg ----------

    [Fact]
    public async Task AFinishedRewrite_IsAnnounced()
    {
        var article = Draft();
        var instrument = Gold();
        var (regenerator, _, _, publisher) = Setup(article, instrument,
            [Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)], Headlines());

        regenerator.Start(article);

        await Until(() => publisher.ReceivedCalls().Any());

        await publisher.Received(1).Publish(
            Arg.Is<MarketChangedMessage>(m => m.Source == MarketChanges.Regenerated),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ADownBroker_StillCompletesTheRewrite()
    {
        // The whole point of MarketChanges.NotifyAsync being best-effort: the article is on
        // disk whether or not the broker is listening, and the console can be told later.
        var article = Draft();
        var instrument = Gold();

        var articles = Substitute.For<IMarketArticleRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        var quotes = Substitute.For<IMarketQuoteRepository>();
        quotes.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>())
            .Returns([Quote(instrument, Target.AddDays(-1), 100m), Quote(instrument, Target, 105m)]);
        var news = Substitute.For<IArticleQuery>();
        news.SearchByTitleAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>(), Arg.Any<DateTime?>())
            .Returns(Headlines());
        var writer = Substitute.For<IMarketArticleWriter>();
        writer.WriteAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("<h1>Nouveau titre</h1><p>Nouveau corps</p>");

        var publisher = Substitute.For<IPublishEndpoint>();
        publisher.Publish(Arg.Any<MarketChangedMessage>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("broker down")));

        var regenerator = new MarketArticleRegenerator(
            instruments, quotes, articles, news, writer, publisher,
            NullLogger<MarketArticleRegenerator>.Instance);

        regenerator.Start(article);

        await Until(() => articles.ReceivedCalls()
            .Any(c => c.GetMethodInfo().Name == nameof(IMarketArticleRepository.SetRegeneratedAsync)));

        await articles.Received(1).SetRegeneratedAsync(
            article.Id, "Nouveau titre", "<p>Nouveau corps</p>", Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }
}