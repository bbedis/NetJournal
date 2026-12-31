using System.Text.Json;
using FluentAssertions;
using NetJournal.Shared.Infrastructure.OpenSearch;

namespace NetJournal.Search.Unit.Tests;

public class SearchRepositoryTimestampTests
{
    [Fact]
    public void MapToArticle_RelabelsNaiveTimestampsToUtc_WithoutShiftingTheNumber()
    {
        // What OpenSearch hands back: a naive number that is really UTC (Kind=Unspecified), the
        // shape that made the API serve "2026-12-31T19:05:59" with no marker — which the browser
        // re-read as client-local time and showed a fresh article as "1 hour ago".
        var naive = new DateTime(2026, 12, 31, 19, 5, 59, 860, DateTimeKind.Unspecified);
        var doc = new SearchDocument
        {
            Id = Guid.NewGuid(),
            Title = "t",
            Content = "c",
            Url = "u",
            SourceName = "s",
            SourceType = "rss",
            PublishedAt = naive,
            CollectedAt = naive,
            Status = "annotated",
            CreatedAt = naive,
            UpdatedAt = naive,
        };

        var article = SearchRepository.MapToArticle(doc);

        article.PublishedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        article.CollectedAt.Kind.Should().Be(DateTimeKind.Utc);
        article.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
        article.UpdatedAt.Kind.Should().Be(DateTimeKind.Utc);
        // SpecifyKind relabels; it must not convert — the stored number is already UTC.
        article.CollectedAt.Ticks.Should().Be(naive.Ticks);

        // The serialized form the browser receives now carries the Z marker.
        var json = JsonSerializer.Serialize(new { createdAt = article.CreatedAt });
        json.Should().Contain("19:05:59").And.Contain("Z");
    }
}