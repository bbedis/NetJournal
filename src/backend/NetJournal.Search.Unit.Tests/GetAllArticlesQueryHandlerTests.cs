using FluentAssertions;
using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Shared.Domain.Entities;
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
        var query = new GetAllArticlesQuery(Query: null, Companies: null, Persons: null, Countries: null, Cities: null, Events: null, Tags: null, FromDate: null, ToDate: null, Page: 2, PageSize: 10);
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
}
