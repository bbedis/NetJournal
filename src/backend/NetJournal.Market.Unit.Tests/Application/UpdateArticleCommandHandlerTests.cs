using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The admin edit-save path (PUT /api/market/articles/{id}). Two rules carry the weight:
// a non-draft is never silently rewritten, and an omitted field keeps the value that is stored
// (the admin dialog PUTs the body alone, so a naive overwrite would blank the title).
public class UpdateArticleCommandHandlerTests
{
    private static MarketArticle Article(string status = "draft", string title = "Titre", string body = "Corps")
        => new(Guid.NewGuid(), "XAU:2026-12-15", "fr", title, body, status, "gpt-oss-20b", "[]", "[]");

    private static (UpdateArticleCommandHandler handler, IMarketArticleRepository articles) Setup(
        MarketArticle existing)
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByIdAsync(existing.Id, Arg.Any<CancellationToken>()).Returns(existing);
        return (new UpdateArticleCommandHandler(articles, Substitute.For<IPublishEndpoint>(),
            NullLogger<UpdateArticleCommandHandler>.Instance), articles);
    }

    [Fact]
    public async Task Draft_RewritesTitleAndBody()
    {
        var article = Article();
        var (handler, articles) = Setup(article);

        var result = await handler.HandleAsync(
            new UpdateArticleCommand(article.Id, "Nouveau titre", "<p>Nouveau corps</p>"), CancellationToken.None);

        result!.Title.Should().Be("Nouveau titre");
        result.Body.Should().Be("<p>Nouveau corps</p>");
        await articles.Received(1).SetContentAsync(
            article.Id, "Nouveau titre", "<p>Nouveau corps</p>", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TitleOmitted_KeepsTheStoredTitle()
    {
        var article = Article(title: "Titre d'origine");
        var (handler, _) = Setup(article);

        var result = await handler.HandleAsync(
            new UpdateArticleCommand(article.Id, null, "<p>Corps</p>"), CancellationToken.None);

        result!.Title.Should().Be("Titre d'origine");
        result.Body.Should().Be("<p>Corps</p>");
    }

    [Fact]
    public async Task Published_Throws_AndWritesNothing()
    {
        var article = Article(status: "published");
        var (handler, articles) = Setup(article);

        var act = async () => await handler.HandleAsync(
            new UpdateArticleCommand(article.Id, "Hacked", null), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        await articles.DidNotReceive().SetContentAsync(
            Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Rejected_Throws()
    {
        var article = Article(status: "rejected");
        var (handler, _) = Setup(article);

        var act = async () => await handler.HandleAsync(
            new UpdateArticleCommand(article.Id, null, "Corps"), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task UnknownId_ThrowsNotFound()
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns((MarketArticle?)null);
        var handler = new UpdateArticleCommandHandler(articles, Substitute.For<IPublishEndpoint>(),
            NullLogger<UpdateArticleCommandHandler>.Instance);

        var act = async () => await handler.HandleAsync(
            new UpdateArticleCommand(Guid.NewGuid(), "Titre", null), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}