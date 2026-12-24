using FluentAssertions;
using FluentValidation.Results;
using NetJournal.Search.Application;
using NetJournal.Search.Validators;
using NetJournal.Shared.Application;

namespace NetJournal.Search.Unit.Tests;

/// <summary>
/// TDD red tests for the date drilldown params (year/month/day) — Phase 1 / T1.1.
/// Covers ALL FOUR validators per plan: SearchQueryValidator, GetAllArticlesQueryValidator,
/// ArticleSearchRequestValidator, GetArticlesRequestValidator.
/// Rules (spec): null-allowed; when non-null — year ∈ [1970, currentYear+1],
/// month ∈ [1, 12], day ∈ [1, 31].
/// </summary>
public class DateDrilldownValidatorTests
{
    private static int CurrentYear => DateTime.UtcNow.Year;

    // Runs the same (year, month, day) triple through all four validators.
    private static async Task<IReadOnlyList<(string Name, ValidationResult Result)>>
        ValidateAll(int? year, int? month, int? day)
    {
        var results = new List<(string Name, ValidationResult Result)>
        {
            ("SearchQueryValidator", await new SearchQueryValidator().ValidateAsync(
                new ArticleSearchQuery(
                    Query: "test", Companies: null, Persons: null, Countries: null, Cities: null,
                    Events: null, Tags: null,
                    Year: year, Month: month, Day: day, Page: 1, PageSize: 20))),

            ("GetAllArticlesQueryValidator", await new GetAllArticlesQueryValidator().ValidateAsync(
                new GetAllArticlesQuery(Query: "test", Year: year, Month: month, Day: day))),

            ("ArticleSearchRequestValidator", await new ArticleSearchRequestValidator().ValidateAsync(
                new ArticleSearchRequest(
                    Query: "test", Companies: null, Persons: null, Countries: null, Cities: null,
                    Events: null, Tags: null,
                    Year: year, Month: month, Day: day, Page: 1, PageSize: 20))),

            ("GetArticlesRequestValidator", await new GetArticlesRequestValidator().ValidateAsync(
                new GetArticlesRequest(Query: "test", Year: year, Month: month, Day: day)))
        };

        results.Select(r => r.Name).Should().HaveCount(4);
        return results;
    }

    private static void AssertAllValid(IReadOnlyList<(string Name, ValidationResult Result)> results)
    {
        foreach (var (name, result) in results)
            result.IsValid.Should().BeTrue($"{name} should accept the date drilldown values");
    }

    private static void AssertAllInvalidOn(
        IReadOnlyList<(string Name, ValidationResult Result)> results, string propertyName)
    {
        foreach (var (name, result) in results)
        {
            result.IsValid.Should().BeFalse($"{name} should reject the {propertyName} value");
            result.Errors.Should().Contain(
                e => e.PropertyName == propertyName,
                $"{name} should report the error on '{propertyName}'");
        }
    }

    // ── All null → valid (existing paths untouched) ────────────────────────────

    [Fact]
    public async Task AllValidators_ShouldAccept_WhenAllDateParamsAreNull()
    {
        var results = await ValidateAll(null, null, null);
        AssertAllValid(results);
    }

    // ── Year ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1969)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AllValidators_ShouldReject_WhenYearBelow1970(int year)
    {
        var results = await ValidateAll(year, null, null);
        AssertAllInvalidOn(results, nameof(ArticleSearchQuery.Year));
    }

    [Fact]
    public async Task AllValidators_ShouldReject_WhenYearAboveCurrentYearPlusOne()
    {
        var results = await ValidateAll(CurrentYear + 2, null, null);
        AssertAllInvalidOn(results, nameof(ArticleSearchQuery.Year));
    }

    [Fact]
    public async Task AllValidators_ShouldReject_WhenYearFarInFuture()
    {
        var results = await ValidateAll(9999, null, null);
        AssertAllInvalidOn(results, nameof(ArticleSearchQuery.Year));
    }

    [Theory]
    [InlineData(1970)]
    [InlineData(2000)]
    public async Task AllValidators_ShouldAccept_WhenYearWithinRange(int year)
    {
        var results = await ValidateAll(year, null, null);
        AssertAllValid(results);
    }

    [Fact]
    public async Task AllValidators_ShouldAccept_WhenYearIsCurrentYearPlusOne()
    {
        var results = await ValidateAll(CurrentYear + 1, null, null);
        AssertAllValid(results);
    }

    [Fact]
    public async Task AllValidators_ShouldAccept_WhenYearIsCurrentYear()
    {
        var results = await ValidateAll(CurrentYear, null, null);
        AssertAllValid(results);
    }

    // ── Month ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    [InlineData(100)]
    public async Task AllValidators_ShouldReject_WhenMonthOutOfRange(int month)
    {
        var results = await ValidateAll(null, month, null);
        AssertAllInvalidOn(results, nameof(ArticleSearchQuery.Month));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(12)]
    public async Task AllValidators_ShouldAccept_WhenMonthWithinRange(int month)
    {
        var results = await ValidateAll(null, month, null);
        AssertAllValid(results);
    }

    // ── Day ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    [InlineData(-1)]
    public async Task AllValidators_ShouldReject_WhenDayOutOfRange(int day)
    {
        var results = await ValidateAll(null, null, day);
        AssertAllInvalidOn(results, nameof(ArticleSearchQuery.Day));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(31)]
    public async Task AllValidators_ShouldAccept_WhenDayWithinRange(int day)
    {
        var results = await ValidateAll(null, null, day);
        AssertAllValid(results);
    }

    // ── Combined valid triple ──────────────────────────────────────────────────

    [Fact]
    public async Task AllValidators_ShouldAccept_FullValidTriple()
    {
        var results = await ValidateAll(2026, 2, 28);
        AssertAllValid(results);
    }
}