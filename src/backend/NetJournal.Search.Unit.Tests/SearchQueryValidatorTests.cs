using FluentAssertions;
using NetJournal.Search.Validators;
using NetJournal.Search.Application;

namespace NetJournal.Search.Unit.Tests;

public class SearchQueryValidatorTests
{
    [Fact]
    public async Task IsValid_ShouldPass_WithValidQuery()
    {
        // Arrange
        var validator = new SearchQueryValidator();
        var query = new ArticleSearchQuery(
            Query: "test",
            Companies: null,
            Persons: null,
            Countries: null,
            Cities: null,
            Events: null,
            Tags: null,
            FromDate: null,
            ToDate: null,
            Page: 1,
            PageSize: 20);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task IsValid_ShouldFail_WhenPageLessThan1()
    {
        // Arrange
        var validator = new SearchQueryValidator();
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
            Page: 0, PageSize: 20);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Page");
    }

    [Fact]
    public async Task IsValid_ShouldFail_WhenPageSizeExceedsMax()
    {
        // Arrange
        var validator = new SearchQueryValidator();
        var query = new ArticleSearchQuery(null, null, null, null, null, null, null, null, null, 1, 1001);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "PageSize");
    }

    [Fact]
    public async Task IsValid_ShouldFail_WhenPageSizeIs0()
    {
        // Arrange
        var validator = new SearchQueryValidator();
        var query = new ArticleSearchQuery(null, null, null, null, null, null, null, null, null, 1, 0);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "PageSize");
    }

    [Fact]
    public async Task IsValid_ShouldFail_WhenQueryExceedsMaxCharacters()
    {
        // Arrange
        var validator = new SearchQueryValidator();
        var query = new ArticleSearchQuery(new string('a', 301), null, null, null, null, null, null, null, null, 1, 20);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Query");
    }

    [Fact]
    public async Task IsValid_ShouldFail_WhenQueryContainsNullCharacters()
    {
        // Arrange
        var validator = new SearchQueryValidator();
        var query = new ArticleSearchQuery("test\0injection", null, null, null, null, null, null, null, null, 1, 20);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "Query");
    }

    [Fact]
    public async Task IsValid_ShouldFail_WhenFromDateIsInvalid()
    {
        // Arrange
        var validator = new SearchQueryValidator();
        var query = new ArticleSearchQuery("test", null, null, null, null, null, null, "invalid-date", null, 1, 20);

        // Act
        var result = await validator.ValidateAsync(query);

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "FromDate");
    }
}
