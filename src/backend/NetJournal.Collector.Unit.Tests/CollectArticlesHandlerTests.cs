using FluentAssertions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Collector.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Messaging;
using NetJournal.Collector.Infrastructure;
using NetJournal.Collector.Infrastructure.Repositories;
using NetJournal.Collector.Infrastructure.Sources;
using NSubstitute;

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

        var publisher = Substitute.For<IRabbitMqPublisher>();

        var handler = new CollectArticlesHandler(
            [rssReader, apiReader],
            repo,
            publisher);

        var result = await handler.HandleAsync(new CollectArticlesCommand(2000), CancellationToken.None);

        result.Retrieved.Should().Be(3);
        result.New.Should().Be(2);
        await rssReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await apiReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await repo.Received(1).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
        await publisher.Received(1).PublishAsync(Topology.CollectorReady, expectedArticles[0], Arg.Any<CancellationToken>());
        await publisher.Received(1).PublishAsync(Topology.CollectorReady, expectedArticles[2], Arg.Any<CancellationToken>());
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

        var publisher = Substitute.For<IRabbitMqPublisher>();

        var handler = new CollectArticlesHandler(
            [reader],
            repo,
            publisher);

        var result = await handler.HandleAsync(new CollectArticlesCommand(10), CancellationToken.None);

        result.Retrieved.Should().Be(10);
        result.New.Should().Be(10);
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

        var publisher = Substitute.For<IRabbitMqPublisher>();

        var handler = new CollectArticlesHandler(
            [firstReader, secondReader],
            repo,
            publisher);

        var result = await handler.HandleAsync(new CollectArticlesCommand(10), CancellationToken.None);

        result.Retrieved.Should().Be(10);
        await firstReader.Received(1).FetchAsync(10, Arg.Any<CancellationToken>());
        await secondReader.Received(0).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }
}
