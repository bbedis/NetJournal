using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Indexer.Infrastructure.Messaging;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Indexer.Unit.Tests;

public class IndexerConsumerTests
{
    private readonly ISearchRepository _search = Substitute.For<ISearchRepository>();
    private readonly IArticleRepository _articles = Substitute.For<IArticleRepository>();
    private readonly IPublishEndpoint _publish = Substitute.For<IPublishEndpoint>();

    private IndexerConsumer Consumer() =>
        new(_search, _articles, _publish, NullLogger<IndexerConsumer>.Instance);

    private static ConsumeContext<AnnotatorDoneMessage> DoneMessage(Guid articleId)
    {
        var context = Substitute.For<ConsumeContext<AnnotatorDoneMessage>>();
        context.Message.Returns(new AnnotatorDoneMessage(articleId, EntityMetadata.Empty));
        return context;
    }

    [Fact]
    public async Task Consume_ShouldIndexTheArticleLoadedById()
    {
        var articleId = Guid.NewGuid();
        var article = Article.New("Title", "Content", "https://test.test/a", "Source", "rss", "annotated");
        _articles.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        await Consumer().Consume(DoneMessage(articleId));

        await _search.Received(1).IndexAsync(article, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consume_ShouldMarkTheArticleIndexed()
    {
        // "indexed", not "annotated": the annotator commits "annotated" before publishing, so
        // re-writing it proved nothing. This write is the only record that the doc exists.
        var articleId = Guid.NewGuid();
        var article = Article.New("Title", "Content", "https://test.test/a", "Source", "rss", "annotated");
        _articles.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);

        await Consumer().Consume(DoneMessage(articleId));

        // The row's own id, not the message's: Article.New generates one, and the consumer
        // persists the article it loaded.
        await _articles.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Id == article.Id && a.Status == "indexed"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consume_ShouldThrow_WhenTheArticleIsGone()
    {
        var articleId = Guid.NewGuid();
        _articles.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns((Article?)null);

        var act = async () => await Consumer().Consume(DoneMessage(articleId));

        await act.Should().ThrowAsync<InvalidOperationException>();
        await _search.DidNotReceive().IndexAsync(Arg.Any<Article>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consume_ShouldAnnounceTheBatch_WhenIndexingCompletesIt()
    {
        // "indexed" is a terminal transition: after the write, the completion check runs, and a
        // batch with nothing left in flight is announced with the total treated count.
        var batchId = Guid.NewGuid();
        var articleId = Guid.NewGuid();
        var article = Article.New("Title", "Content", "https://test.test/a", "Source", "rss", "annotated")
            with { Id = articleId, BatchId = batchId };
        _articles.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);
        _articles.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 0, Total: 7));

        await Consumer().Consume(DoneMessage(articleId));

        await _articles.Received(1).CountBatchAsync(batchId, Arg.Any<CancellationToken>());
        await _publish.Received(1).Publish(
            Arg.Is<ArticlesBatchIndexed>(m => m.BatchId == batchId && m.TotalCount == 7),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Consume_ShouldStaySilent_WhenRowsAreStillInFlight()
    {
        var batchId = Guid.NewGuid();
        var articleId = Guid.NewGuid();
        var article = Article.New("Title", "Content", "https://test.test/a", "Source", "rss", "annotated")
            with { Id = articleId, BatchId = batchId };
        _articles.GetByIdAsync(articleId, Arg.Any<CancellationToken>()).Returns(article);
        _articles.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 3, Total: 10));

        await Consumer().Consume(DoneMessage(articleId));

        await _articles.Received(1).CountBatchAsync(batchId, Arg.Any<CancellationToken>());
        await _publish.DidNotReceive()
            .Publish(Arg.Any<ArticlesBatchIndexed>(), Arg.Any<CancellationToken>());
    }
}