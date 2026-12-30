using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Market.Domain.Messages;
using NetJournal.Shared.Exceptions;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The admin "Regenerate" button (POST /api/market/articles/{id}/regenerate). The handler is the
// quick half only: guard, mark the row, publish the work, answer. The pass itself is covered by
// MarketArticleConsumerTests — the consumers own the LLM call now, not this process.
public class RegenerateArticleCommandHandlerTests
{
    private static MarketArticle Draft(
        string status = "draft", string topicKey = "XAU:2026-12-17", DateTime? regeneratingAt = null)
        => new(Guid.NewGuid(), topicKey, "fr", "Ancien titre", "<p>Ancien corps</p>", status,
            "gpt-oss-20b", "[]", "[]", null, regeneratingAt);

    private static (RegenerateArticleCommandHandler handler,
                    IMarketArticleRepository articles,
                    IPublishEndpoint publisher) Setup(MarketArticle existing)
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);

        var publisher = Substitute.For<IPublishEndpoint>();

        return (new RegenerateArticleCommandHandler(
                    articles, publisher, Substitute.For<ILogger<RegenerateArticleCommandHandler>>()),
                articles, publisher);
    }

    // The message has to carry the row id, or the consumer would write a second draft instead of
    // rewriting the one the console asked about.
    private static MarketArticleRequested RewrittenOf(MarketArticle article) =>
        Arg.Is<MarketArticleRequested>(m =>
            m.ArticleId == article.Id &&
            m.TopicKey == article.TopicKey &&
            m.Language == article.Language);

    [Fact]
    public async Task Draft_IsMarkedAndPublishedWithoutWaitingForThePass()
    {
        var article = Draft();
        var (handler, articles, publisher) = Setup(article);

        var result = await handler.HandleAsync(new RegenerateArticleCommand(article.Id), CancellationToken.None);

        // The row is marked before the publish, so a consumer that picks the message up cannot
        // reach it before the marker exists.
        await articles.Received(1).SetRegeneratingAsync(
            article.Id, Arg.Any<DateTime>(), Arg.Any<CancellationToken>());
        await publisher.Received(1).Publish(RewrittenOf(article), Arg.Any<CancellationToken>());

        result!.RegeneratingAt.Should().NotBeNull();
        result.Status.Should().Be("draft"); // queueing never publishes
    }

    // The marker has to be ANNOUNCED, not merely written. The consumer announces on completion, so
    // a handler that only queues stays silent for the whole LLM pass — and the other consoles
    // cannot poll their way out, because their poll is driven by the marker they cannot see.
    [Fact]
    public async Task Draft_IsAnnouncedSoTheOtherConsolesSeeTheSpinner()
    {
        var article = Draft();
        var (handler, _, publisher) = Setup(article);

        await handler.HandleAsync(new RegenerateArticleCommand(article.Id), CancellationToken.None);

        await publisher.Received(1).Publish(
            Arg.Is<MarketChangedMessage>(m => m.Source == MarketChanges.Regenerated),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AlreadyRunning_Throws_AndQueuesNothing()
    {
        var article = Draft(regeneratingAt: DateTime.UtcNow.AddMinutes(-1));
        var (handler, articles, publisher) = Setup(article);

        var act = async () => await handler.HandleAsync(
            new RegenerateArticleCommand(article.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        await articles.DidNotReceive().SetRegeneratingAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await publisher.DidNotReceive().Publish(
            Arg.Any<MarketArticleRequested>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StaleMarker_IsTakenOver_RatherThanLockingTheRowForever()
    {
        // A crashed process leaves the marker behind. After the window the next click wins.
        var article = Draft(regeneratingAt: DateTime.UtcNow.AddMinutes(-30));
        var (handler, _, publisher) = Setup(article);

        var result = await handler.HandleAsync(new RegenerateArticleCommand(article.Id), CancellationToken.None);

        result.Should().NotBeNull();
        await publisher.Received(1).Publish(RewrittenOf(article), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Published_Throws_AndQueuesNothing()
    {
        var article = Draft(status: "published");
        var (handler, articles, publisher) = Setup(article);

        var act = async () => await handler.HandleAsync(
            new RegenerateArticleCommand(article.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        await publisher.DidNotReceive().Publish(
            Arg.Any<MarketArticleRequested>(), Arg.Any<CancellationToken>());
        await articles.DidNotReceive().SetRegeneratingAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnknownId_ThrowsNotFound()
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((MarketArticle?)null);
        var handler = new RegenerateArticleCommandHandler(
            articles, Substitute.For<IPublishEndpoint>(),
            Substitute.For<ILogger<RegenerateArticleCommandHandler>>());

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