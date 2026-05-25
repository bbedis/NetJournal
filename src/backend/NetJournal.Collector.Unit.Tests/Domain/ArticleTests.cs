using FluentAssertions;
using NetJournal.Collector.Domain.Entities;

namespace NetJournal.Collector.Unit.Tests.Domain;

public class ArticleTests
{
    [Fact]
    public void New_ShouldSetDefaults()
    {
        var article = Article.New("T", "C", "https://x.com/1", "S", "rss");

        article.Id.Should().NotBeEmpty();
        article.CollectedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        article.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        article.Status.Should().Be("pending_annotation");
        article.UrlHash.Should().NotBeEmpty();
    }

    [Fact]
    public void UrlHash_ShouldBeDeterministic_ForSameUrl()
    {
        var a1 = Article.New("T", "C", "https://example.com", "S", "rss");
        var a2 = Article.New("T2", "C2", "https://example.com", "S2", "api");

        a1.UrlHash.Should().Be(a2.UrlHash);
    }
}
