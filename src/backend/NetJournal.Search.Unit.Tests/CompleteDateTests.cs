using FluentAssertions;
using NetJournal.Shared.Infrastructure.OpenSearch;
using Xunit;

namespace NetJournal.Search.Unit.Tests;

/// <summary>
/// The extractor answers with partial dates sometimes, and OpenSearch maps eventDate as `date` —
/// a value it cannot parse fails the WHOLE document, making the article unindexable. These are the
/// exact strings seen in production on 2026-12-24, not invented ones.
/// </summary>
public class CompleteDateTests
{
    [Theory]
    [InlineData("2023-10-??")]
    [InlineData("2027-01")]
    [InlineData("2024-??-??")]
    [InlineData("2026-??-20")]
    [InlineData("2025-04-??")]
    [InlineData("2025-??-??")]
    [InlineData("2026-??-??")]
    [InlineData("2023-02-29")] // well-formed but impossible: 2023 is not a leap year
    public void CompleteDate_ShouldDrop_EveryPartialFormSeenInTheCorpus(string value)
    {
        SearchRepository.CompleteDate(value).Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void CompleteDate_ShouldDrop_Blank(string? value)
    {
        SearchRepository.CompleteDate(value).Should().BeNull();
    }

    [Theory]
    [InlineData("2024-12-24")]
    [InlineData("2027-01-01")]
    [InlineData("2024-02-29")] // 2024 IS a leap year, so this one is real
    public void CompleteDate_ShouldKeep_ACompleteDate(string value)
    {
        SearchRepository.CompleteDate(value).Should().Be(value);
    }

    [Fact]
    public void CompleteDate_ShouldNotPromote_AValueThatMerelyParses()
    {
        // Filling in a day the model never gave would be inventing data, so a timestamp or a
        // loose form is dropped rather than normalised into a date.
        SearchRepository.CompleteDate("2024-12-24T00:00:00Z").Should().BeNull();
        SearchRepository.CompleteDate("24/12/2024").Should().BeNull();
    }
}