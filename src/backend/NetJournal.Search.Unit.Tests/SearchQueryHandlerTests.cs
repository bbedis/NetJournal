using FluentAssertions;
using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared;
using NSubstitute;

namespace NetJournal.Search.Unit.Tests;

public class SearchQueryHandlerTests
{
    [Fact]
    public async Task HandleAsync_ShouldDelegateToRepository_WithCorrectQuery()
    {
        // Arrange
        var expectedHits = new[]
        {
            Article.New("Test Article", "Some content about ACME Corp", "https://test.com", "TestSource", "rss")
        };
        var expectedResult = new SearchResult(expectedHits, 1, new SearchFacets([], [], [], [], [], []));

        var repo = Substitute.For<ISearchRepository>();
        repo.SearchAsync(Arg.Any<ArticleSearchQuery>(), Arg.Any<CancellationToken>())
            .Returns(expectedResult);

        var handler = new SearchQueryHandler(repo);

        // Act
        ArticleSearchQuery query = new(
            Query: "ACME",
            Companies: ["ACME Corp"],
            Persons: null,
            Countries: null,
            Cities: null,
            Events: null,
            Tags: null,
            FromDate: null,
            ToDate: null,
            Page: 1,
            PageSize: 20);

        var result = await handler.HandleAsync(query, CancellationToken.None);

        // Assert
        await repo.Received(1).SearchAsync(
            Arg.Is<ArticleSearchQuery>(q =>
                q.Query == "ACME" &&
                q.Companies != null && q.Companies.Contains("ACME Corp") &&
                q.Query == "ACME" &&
                q.Page == 1 &&
                q.PageSize == 20),
            Arg.Any<CancellationToken>());
        result.Hits.Should().HaveCount(1);
        result.Total.Should().Be(1);
    }

    [Fact]
    public async Task HandleAsync_ShouldReturnAllHits_WhenNoFilters()
    {
        // Arrange
        var expectedHits = new[]
        {
            Article.New("Article 1", "Content 1", "https://test1.com", "TestSource", "rss"),
            Article.New("Article 2", "Content 2", "https://test2.com", "TestSource", "rss"),
        };
        var expectedResult = new SearchResult(expectedHits, 2, new SearchFacets([], [], [], [], [], []));

        var repo = Substitute.For<ISearchRepository>();
        repo.SearchAsync(Arg.Any<ArticleSearchQuery>(), Arg.Any<CancellationToken>())
            .Returns(expectedResult);

        var handler = new SearchQueryHandler(repo);

        // Act
        var query = new ArticleSearchQuery(
            Query: null,
            Companies: null,
            Persons: null,
            Countries: null,
            Cities: null,
            Events: null,
            Tags: null,
            FromDate: null,
            ToDate: null,
            Page: 1, PageSize: 50);
        var result = await handler.HandleAsync(query, CancellationToken.None);

        // Assert
        result.Hits.Should().HaveCount(2);
        result.Total.Should().Be(2);
    }
}
