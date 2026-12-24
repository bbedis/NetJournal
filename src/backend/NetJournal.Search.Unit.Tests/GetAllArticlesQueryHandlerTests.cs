using FluentAssertions;
using NetJournal.Search.Application;
using NetJournal.Shared.Application;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NSubstitute;

namespace NetJournal.Search.Unit.Tests;

public class GetAllArticlesQueryHandlerTests
{
    [Fact]
    public async Task HandleAsync_ShouldReturnPaginatedResults()
    {
        // Arrange
        var expectedHits = new[]
        {
            Article.New("Article 1", "Content", "https://test1.com", "Test", "rss")
        };
        var expectedResult = new SearchResult(expectedHits, 1, new SearchFacets([], [], [], [], [], []));

        var repo = Substitute.For<ISearchRepository>();
        repo.SearchAsync(Arg.Any<ArticleSearchQuery>(), Arg.Any<CancellationToken>())
            .Returns(expectedResult);

        var handler = new GetAllArticlesQueryHandler(repo);

        // Act
        var query = new GetAllArticlesQuery(Query: null, Companies: null, Persons: null, Countries: null, Cities: null, Events: null, Tags: null, Page: 2, PageSize: 10);
        var result = await handler.HandleAsync(query, CancellationToken.None);

        // Assert
        result.Items.Should().HaveCount(1);
        result.Total.Should().Be(1);
        result.Page.Should().Be(2);
        result.PageSize.Should().Be(10);

        await repo.Received(1).SearchAsync(
            Arg.Is<ArticleSearchQuery>(q => q.Page == 2 && q.PageSize == 10),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(2026, 6, 15)]
    [InlineData(2026, 6, null)]
    [InlineData(2026, null, null)]
    [InlineData(null, null, null)]
    public async Task HandleAsync_ShouldPassThrough_DateDrilldownParams(
        int? year, int? month, int? day)
    {
        // Arrange
        var repo = Substitute.For<ISearchRepository>();
        repo.SearchAsync(Arg.Any<ArticleSearchQuery>(), Arg.Any<CancellationToken>())
            .Returns(new SearchResult([], 0, new SearchFacets([], [], [], [], [], [])));
        var handler = new GetAllArticlesQueryHandler(repo);

        // Act — GetAllArticlesQuery carries year/month/day into ArticleSearchQuery
        await handler.HandleAsync(new GetAllArticlesQuery(
            Query: null, Companies: null, Persons: null, Countries: null, Cities: null,
            Events: null, Tags: null,
            Year: year, Month: month, Day: day, Page: 1, PageSize: 10), CancellationToken.None);

        // Assert
        await repo.Received(1).SearchAsync(
            Arg.Is<ArticleSearchQuery>(q => q.Year == year && q.Month == month && q.Day == day),
            Arg.Any<CancellationToken>());
    }
}