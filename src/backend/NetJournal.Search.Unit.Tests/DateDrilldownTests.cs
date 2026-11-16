using FluentAssertions;
using NetJournal.Search.Infrastructure.OpenSearch;

namespace NetJournal.Search.Unit.Tests;

/// <summary>
/// T2.1 — pure units extracted from SearchRepository for the date drilldown (Phase 2).
/// No OpenSearch, no containers: BuildDateRange (UTC boundaries) and ExtractDateField
/// (date_histogram epoch-ms bucket keys → int[] with the input order preserved — ordering
/// is the aggregation's job, not the extractor's).
/// </summary>
public class DateDrilldownTests
{
    // ── BuildDateRange ───────────────────────────────────────────────────────────

    private static DateTime Utc(int y, int m, int d) =>
        DateTime.SpecifyKind(new DateTime(y, m, d), DateTimeKind.Utc);

    [Fact]
    public void BuildDateRange_AllNull_ReturnsNoRange()
    {
        var (gte, lt) = DateDrilldown.BuildDateRange(null, null, null);

        gte.Should().BeNull();
        lt.Should().BeNull();
    }

    [Fact]
    public void BuildDateRange_YearOnly_StartOfYearToStartOfNextYear()
    {
        var (gte, lt) = DateDrilldown.BuildDateRange(2026, null, null);

        gte.Should().Be(Utc(2026, 1, 1));
        lt.Should().Be(Utc(2027, 1, 1));
    }

    [Fact]
    public void BuildDateRange_YearAndMonth_StartOfMonthToStartOfNextMonth()
    {
        var (gte, lt) = DateDrilldown.BuildDateRange(2026, 2, null);

        gte.Should().Be(Utc(2026, 2, 1));
        lt.Should().Be(Utc(2026, 3, 1));
    }

    [Fact]
    public void BuildDateRange_LeapYearFebruary_EndOfFeb()
    {
        // 2028 is a leap year: month 2 (Feb) → LT must be 2028-03-01, not 2028-03-01 +1d.
        var (gte, lt) = DateDrilldown.BuildDateRange(2028, 2, null);

        gte.Should().Be(Utc(2028, 2, 1));
        lt.Should().Be(Utc(2028, 3, 1));
    }

    [Fact]
    public void BuildDateRange_YearMonthDay_InclusiveDayBoundary()
    {
        var (gte, lt) = DateDrilldown.BuildDateRange(2026, 12, 31);

        gte.Should().Be(Utc(2026, 12, 31));
        lt.Should().Be(Utc(2027, 1, 1));
    }

    [Fact]
    public void BuildDateRange_DecemberMonthWithoutDay_RollsToNextYear()
    {
        var (gte, lt) = DateDrilldown.BuildDateRange(2026, 12, null);

        gte.Should().Be(Utc(2026, 12, 1));
        lt.Should().Be(Utc(2027, 1, 1));
    }

    [Fact]
    public void BuildDateRange_BoundariesAreUtcKind()
    {
        var (gte, _) = DateDrilldown.BuildDateRange(2026, 6, 15);

        gte.Should().NotBeNull();
        gte!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    // ── ExtractDateField ─────────────────────────────────────────────────────────

    private static long Ms(int y, int m, int d) =>
        new DateTimeOffset(y, m, d, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public void ExtractDateField_Year_PreservesInputOrder_NoResort()
    {
        var input = new[] { Ms(2025, 1, 1), Ms(2026, 1, 1) };

        var years = DateDrilldown.ExtractDateField(input, DateUnit.Year);

        years.Should().Equal(2025, 2026);
    }

    [Fact]
    public void ExtractDateField_DeliberatelyOutOfOrderInput_StaysOutOfOrder()
    {
        // Proves the extractor does NOT re-sort — ordering is the aggregation's job.
        var input = new[] { Ms(2026, 6, 1), Ms(2025, 1, 1), Ms(2026, 1, 1) };

        var years = DateDrilldown.ExtractDateField(input, DateUnit.Year);

        years.Should().Equal(2026, 2025, 2026);
    }

    [Fact]
    public void ExtractDateField_Month_ReturnsMonthNumbersInInputOrder()
    {
        var input = new[] { Ms(2026, 6, 15), Ms(2026, 1, 1) };

        var months = DateDrilldown.ExtractDateField(input, DateUnit.Month);

        months.Should().Equal(6, 1);
    }

    [Fact]
    public void ExtractDateField_Day_ReturnsDayNumbersInInputOrder()
    {
        var input = new[] { Ms(2026, 6, 15), Ms(2026, 6, 1) };

        var days = DateDrilldown.ExtractDateField(input, DateUnit.Day);

        days.Should().Equal(15, 1);
    }

    [Fact]
    public void ExtractDateField_Empty_ReturnsEmptyArray()
    {
        var result = DateDrilldown.ExtractDateField(Array.Empty<long>(), DateUnit.Year);

        result.Should().BeEmpty();
    }
}
