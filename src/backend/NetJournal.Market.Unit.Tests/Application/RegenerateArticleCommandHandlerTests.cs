using FluentAssertions;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The admin "Regenerate" button (POST /api/market/articles/{id}/regenerate). The handler is now
// the quick half only: guard, mark the row, hand the work to MarketArticleRegenerator, answer.
// The pass itself is covered by MarketArticleRegeneratorTests.
public class RegenerateArticleCommandHandlerTests
{
    private static MarketArticle Draft(
        string status = "draft", string topicKey = "XAU:2026-12-17", DateTime? regeneratingAt = null)
        => new(Guid.NewGuid(), topicKey, "fr", "Ancien titre", "<p>Ancien corps</p>", status,
            "gpt-oss-20b", "[]", "[]", null, regeneratingAt);

    private static (RegenerateArticleCommandHandler handler,
                    IMarketArticleRepository articles,
                    IMarketArticleRegenerator regenerator) Setup(MarketArticle existing)
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);

        var regenerator = Substitute.For<IMarketArticleRegenerator>();

        return (new RegenerateArticleCommandHandler(articles, regenerator), articles, regenerator);
    }

    [Fact]
    public async Task Draft_IsMarkedAndHandedOffWithoutWaitingForThePass()
    {
        var article = Draft();
        var (handler, articles, regenerator) = Setup(article);

        var result = await handler.HandleAsync(new RegenerateArticleCommand(article.Id), CancellationToken.None);

        // The row is marked before the hand-off, so a reader of the list can never miss it.
        await articles.Received(1).SetRegeneratingAsync(
            article.Id, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        regenerator.Received(1).Start(Arg.Is<MarketArticle>(a => a.Id == article.Id));

        result!.RegeneratingAt.Should().NotBeNull();
        result.Status.Should().Be("draft"); // queueing never publishes
    }

    [Fact]
    public async Task AlreadyRunning_Throws_AndQueuesNothing()
    {
        var article = Draft(regeneratingAt: DateTime.UtcNow.AddMinutes(-1));
        var (handler, articles, regenerator) = Setup(article);

        var act = async () => await handler.HandleAsync(
            new RegenerateArticleCommand(article.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        await articles.DidNotReceive().SetRegeneratingAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        regenerator.DidNotReceive().Start(Arg.Any<MarketArticle>());
    }

    [Fact]
    public async Task StaleMarker_IsTakenOver_RatherThanLockingTheRowForever()
    {
        // A crashed process leaves the marker behind. After the window the next click wins.
        var article = Draft(regeneratingAt: DateTime.UtcNow.AddMinutes(-30));
        var (handler, _, regenerator) = Setup(article);

        var result = await handler.HandleAsync(new RegenerateArticleCommand(article.Id), CancellationToken.None);

        result.Should().NotBeNull();
        regenerator.Received(1).Start(Arg.Any<MarketArticle>());
    }

    [Fact]
    public async Task Published_Throws_AndQueuesNothing()
    {
        var article = Draft(status: "published");
        var (handler, articles, regenerator) = Setup(article);

        var act = async () => await handler.HandleAsync(
            new RegenerateArticleCommand(article.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        regenerator.DidNotReceive().Start(Arg.Any<MarketArticle>());
        await articles.DidNotReceive().SetRegeneratingAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnknownId_ThrowsNotFound()
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((MarketArticle?)null);
        var handler = new RegenerateArticleCommandHandler(
            articles, Substitute.For<IMarketArticleRegenerator>());

        var act = async () => await handler.HandleAsync(
            new RegenerateArticleCommand(Guid.NewGuid()), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    // ---------- topic key ----------

    [Theory]
    [InlineData("XAU:2026-12-17", "XAU", "2026-12-17")]
    [InlineData("BZ.F:2026-01-05", "BZ.F", "2026-01-05")]
    [InlineData("not-a-topic-key", null, null)]
    [InlineData("XAU:not-a-date", null, null)]
    public void SplitTopicKey_RejectsAnythingTheDailyPassCouldNotHaveWritten(
        string topicKey, string? symbol, string? date)
    {
        if (symbol is null)
        {
            var act = () => RegenerateArticleCommandHandler.SplitTopicKey(topicKey);
            act.Should().Throw<BadRequestException>();
            return;
        }

        var (gotSymbol, gotDate) = RegenerateArticleCommandHandler.SplitTopicKey(topicKey);
        gotSymbol.Should().Be(symbol);
        gotDate.ToString("yyyy-MM-dd").Should().Be(date);
    }
}