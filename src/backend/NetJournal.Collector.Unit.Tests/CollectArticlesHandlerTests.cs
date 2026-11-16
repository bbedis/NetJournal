using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Collector.Infrastructure.Sources;
using NSubstitute;
using MassTransit;

namespace NetJournal.Collector.Unit.Tests;

public class CollectArticlesHandlerTests
{
    [Fact]
    public async Task HandleAsync_ShouldFetchFromAllReaders_AndStore_NewArticles_And_Publish()
    {
        var expectedArticles = new List<Article>
        {
            Article.New("Art 1", "C1", "https://example.com/1", "RSS", "rss"),
            Article.New("Art 2", "C2", "https://example.com/2", "API", "api"),
            Article.New("Art 3", "C3", "https://example.com/3", "RSS", "rss")
        };

        var rssReader = Substitute.For<ISourceReader>();
        rssReader.FetchAsync(2000, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>([expectedArticles[0], expectedArticles[1]]));

        var apiReader = Substitute.For<ISourceReader>();
        apiReader.FetchAsync(1998, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>([expectedArticles[2]]));

        var newArticles = new List<Article> { expectedArticles[0], expectedArticles[2] };
        var repo = Substitute.For<IArticleRepository>();
        repo.InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(newArticles));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler(
            [rssReader, apiReader],
            repo,
            bus,
            NullLogger<CollectArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new CollectArticlesCommand(2000), CancellationToken.None);

        result.Retrieved.Should().Be(3);
        result.New.Should().Be(2);
        await rssReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await apiReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await repo.Received(1).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == expectedArticles[0].Id), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == expectedArticles[2].Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_ShouldStopWhenMaxReached()
    {
        var overflowArticles = Enumerable.Range(1, 100).Select(i =>
            Article.New($"Art {i}", $"C{i}", $"https://example.com/{i}", "RSS", "rss"));

        var reader = Substitute.For<ISourceReader>();
        reader.FetchAsync(10, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(overflowArticles));

        var repo = Substitute.For<IArticleRepository>();
        repo.InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(overflowArticles.Take(10).ToList()));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler(
            [reader],
            repo,
            bus,
            NullLogger<CollectArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new CollectArticlesCommand(10), CancellationToken.None);

        result.Retrieved.Should().Be(10);
        result.New.Should().Be(10);
    }

    [Fact]
    public async Task HandleAsync_ShouldSkipThrowingReader_AndStill_Collect_From_Others()
    {
        // A source that throws (e.g. an upstream 429 "Too Many Requests") must not
        // abort the whole cycle: the working sources still collect and are stored.
        var goodReader = Substitute.For<ISourceReader>();
        goodReader.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(
            [Article.New("Good", "C", "https://example.com/good", "RSS", "rss")]));

        var badReader = Substitute.For<ISourceReader>();
        badReader.When(x => x.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
            .Throws(new HttpRequestException("429 Too Many Requests"));

        var repo = Substitute.For<IArticleRepository>();
        repo.InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IEnumerable<Article>>(
                ci.Arg<IEnumerable<Article>>().ToList()));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler(
            [goodReader, badReader],
            repo,
            bus,
            NullLogger<CollectArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new CollectArticlesCommand(2000), CancellationToken.None);

        result.Retrieved.Should().Be(1);
        result.New.Should().Be(1);
        await goodReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await badReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await repo.Received(1).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_ShouldReturnZero_When_All_Readers_Throw()
    {
        // Every source down (all 429): the cycle degrades gracefully to 0, never throws,
        // so the next cycle (10 min e2e / 6h prod) retries cleanly.
        var repo = Substitute.For<IArticleRepository>();
        repo.InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IEnumerable<Article>>(
                ci.Arg<IEnumerable<Article>>().ToList()));

        var readers = new List<ISourceReader>();
        for (var i = 0; i < 3; i++)
        {
            var r = Substitute.For<ISourceReader>();
            r.When(x => x.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
                .Throws(new HttpRequestException("429 Too Many Requests"));
            readers.Add(r);
        }

        var handler = new CollectArticlesHandler(readers, repo, Substitute.For<IPublishEndpoint>(),
            NullLogger<CollectArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new CollectArticlesCommand(2000), CancellationToken.None);

        result.Retrieved.Should().Be(0);
        result.New.Should().Be(0);
        // The repo is still consulted (empty batch) — no cycle-wide abort.
        await repo.Received(1).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_ShouldRespectMaxArticlesAcrossReaders()
    {
        var firstReaderArticles = Enumerable.Range(1, 15).Select(i =>
            Article.New($"A{i}", "C", $"https://ex.com/{i}", "RSS", "rss"));

        var secondReaderArticles = Enumerable.Range(16, 15).Select(i =>
            Article.New($"A{i}", "C", $"https://ex.com/{i}", "RSS", "rss"));

        var firstReader = Substitute.For<ISourceReader>();
        firstReader.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(firstReaderArticles));

        var secondReader = Substitute.For<ISourceReader>();
        secondReader.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(secondReaderArticles));

        var repo = Substitute.For<IArticleRepository>();
        repo.InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<Article>>(firstReaderArticles.ToList()));

        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler(
            [firstReader, secondReader],
            repo,
            bus,
            NullLogger<CollectArticlesHandler>.Instance);

        var result = await handler.HandleAsync(new CollectArticlesCommand(10), CancellationToken.None);

        result.Retrieved.Should().Be(10);
        await firstReader.Received(1).FetchAsync(10, Arg.Any<CancellationToken>());
        await secondReader.Received(0).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }
}
