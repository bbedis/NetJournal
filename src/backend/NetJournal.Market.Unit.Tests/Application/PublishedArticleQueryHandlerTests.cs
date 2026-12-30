using FluentAssertions;
using NetJournal.Market.Application;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The public read path. The rule under test is that the status filter is the store's job: the
// handler must ask the store for published rows and pass the language through, never load the
// whole table and narrow it in memory.
public class PublishedArticleQueryHandlerTests
{
    private static MarketArticle Article(string status = "published")
        => new(Guid.NewGuid(), "XAU:2026-12-15", "fr", "Titre", "Corps", status, "gpt-oss-20b", "[]", "[]");

    [Fact]
    public async Task AsksTheStoreForPublishedRows_NotForEverything()
    {
        var published = new[] { Article() };
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetPublishedAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(published);
        var handler = new GetPublishedArticlesQueryHandler(articles);

        var result = await handler.HandleAsync(new GetPublishedArticlesQuery(null), CancellationToken.None);

        result.Should().BeSameAs(published);
        await articles.Received(1).GetPublishedAsync(null, Arg.Any<CancellationToken>());
        await articles.DidNotReceive().GetAllAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PassesTheLanguageThrough_WithoutFilteringHere()
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetPublishedAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<MarketArticle>());
        var handler = new GetPublishedArticlesQueryHandler(articles);

        await handler.HandleAsync(new GetPublishedArticlesQuery("en"), CancellationToken.None);

        await articles.Received(1).GetPublishedAsync("en", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ById_PassesTheIdAndReturnsWhatTheStoreFound()
    {
        var article = Article();
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetPublishedByIdAsync(article.Id, Arg.Any<CancellationToken>()).Returns(article);
        var handler = new GetPublishedArticleQueryHandler(articles);

        var result = await handler.HandleAsync(new GetPublishedArticleQuery(article.Id), CancellationToken.None);

        result.Should().BeSameAs(article);
        await articles.Received(1).GetPublishedByIdAsync(article.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnknownId_ReadsAsNull()
    {
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetPublishedByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((MarketArticle?)null);
        var handler = new GetPublishedArticleQueryHandler(articles);

        var result = await handler.HandleAsync(new GetPublishedArticleQuery(Guid.NewGuid()), CancellationToken.None);

        result.Should().BeNull();
        await articles.DidNotReceive().GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Subjects_HandsGroupingThresholdAndCountToTheStore()
    {
        // A five-row rail must not cost a full-table read: the selection is the store's, so the
        // handler passes all three and narrows nothing here.
        var subjects = new[] { new ArticleSubject(Article(), "NVDA", new DateOnly(2026, 12, 18), 11.75m) };
        var articles = Substitute.For<IMarketArticleRepository>();
        articles.GetSubjectsAsync(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(subjects);
        var handler = new GetArticleSubjectsQueryHandler(articles);

        var result = await handler.HandleAsync(
            new GetArticleSubjectsQuery("en", 2m, 5), CancellationToken.None);

        result.Should().BeSameAs(subjects);
        await articles.Received(1).GetSubjectsAsync("en", 2m, 5, Arg.Any<CancellationToken>());
        await articles.DidNotReceive().GetPublishedAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    // AddCQRS discovers handlers by reflection (Shared/DependencyInjection.cs), so nothing is
    // registered by hand. A handler that were abstract or not in the scanned assembly would compile
    // fine and then fail at the first request; this mirrors the scanner's own predicate.
    [Theory]
    [InlineData(typeof(GetPublishedArticlesQueryHandler), typeof(GetPublishedArticlesQuery),
        typeof(IEnumerable<MarketArticle>))]
    [InlineData(typeof(GetPublishedArticleQueryHandler), typeof(GetPublishedArticleQuery), typeof(MarketArticle))]
    [InlineData(typeof(GetArticleSubjectsQueryHandler), typeof(GetArticleSubjectsQuery),
        typeof(IEnumerable<ArticleSubject>))]
    public void HandlerIsDiscoverableByTheCqrsScan(Type handler, Type query, Type result)
    {
        handler.IsAbstract.Should().BeFalse();
        handler.IsPublic.Should().BeTrue();
        handler.GetInterfaces().Should().Contain(
            typeof(IQueryHandler<,>).MakeGenericType(query, result));
    }
}