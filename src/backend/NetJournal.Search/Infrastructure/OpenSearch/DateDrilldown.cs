namespace NetJournal.Search.Infrastructure.OpenSearch;

/// <summary>
/// Which calendar field a <c>date_histogram</c> bucket key represents.
/// </summary>
public enum DateUnit
{
    Year,
    Month,
    Day
}

/// <summary>
/// Pure, container-free units of the date drilldown (Phase 2). Extracted from
/// <see cref="SearchRepository"/> so the range math and bucket extraction are
/// unit-testable without OpenSearch. No <c>OpenSearch.Client</c> usage here —
/// these are plain functions, keeping the third-party dependency confined to
/// <see cref="SearchRepository"/> per the project decoupling rule.
/// </summary>
public static class DateDrilldown
{
    /// <summary>
    /// Build the inclusive UTC-day range for the deepest selected level:
    /// <list type="bullet">
    /// <item>year only → <c>[Jan 1 {year}, Jan 1 {year+1})</c></item>
    /// <item>year+month → <c>[{month}-01, first day of next month)</c> (rolls past
    ///   Dec into the next year; Feb of a leap year ends at Mar 1)</item>
    /// <item>year+month+day → <c>[{day}, {day}+1)</c></item>
    /// </list>
    /// All boundaries are UTC. Returns <c>(null, null)</c> when no level is selected,
    /// so the caller emits no date clause.
    /// </summary>
    public static (DateTime? Gte, DateTime? Lt) BuildDateRange(int? year, int? month, int? day)
    {
        if (year is null)
            return (null, null);

        // The deepest selected level defines the range; shallower levels are ignored.
        DateTime gte;
        DateTime lt;
        if (month is null)
        {
            gte = new DateTime(year.Value, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            lt = new DateTime(year.Value + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }
        else if (day is null)
        {
            gte = new DateTime(year.Value, month.Value, 1, 0, 0, 0, DateTimeKind.Utc);
            lt = gte.AddMonths(1);
        }
        else
        {
            gte = new DateTime(year.Value, month.Value, day.Value, 0, 0, 0, DateTimeKind.Utc);
            lt = gte.AddDays(1);
        }

        return (gte, lt);
    }

    /// <summary>
    /// Map <c>date_histogram</c> bucket keys (epoch milliseconds, UTC) to the wanted
    /// calendar field. The input order is preserved verbatim — the ordering
    /// (years desc, months/days asc) is produced by the aggregation, not here — so a
    /// caller feeding a deliberately out-of-order sequence gets it back unchanged.
    /// An empty sequence yields an empty array.
    /// </summary>
    public static int[] ExtractDateField(IEnumerable<long> bucketKeysUtcMs, DateUnit unit)
    {
        var dates = bucketKeysUtcMs
            .Select(ms => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime)
            .ToArray();

        return unit switch
        {
            DateUnit.Year => dates.Select(d => d.Year).ToArray(),
            DateUnit.Month => dates.Select(d => d.Month).ToArray(),
            DateUnit.Day => dates.Select(d => d.Day).ToArray(),
            _ => []
        };
    }
}
