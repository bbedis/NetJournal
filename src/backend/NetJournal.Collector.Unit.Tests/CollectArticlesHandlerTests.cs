using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared.Infrastructure;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using MassTransit;

namespace NetJournal.Collector.Unit.Tests;

// T3.1 — the handler is a BOUNDED PARALLEL per-source pipeline: each source runs a complete,
// isolated fetch -> insert -> publish, and a per-source MaxArticles cap (no shared budget). The
// tests pin that contract: per-source batching, per-source cap, empty-batch skipping, isolation,
// the concurrency bound, cancellation propagation, and thread-safe aggregation.
public class CollectArticlesHandlerTests
{
    private static ILogger<CollectArticlesHandler> Logger => NullLogger<CollectArticlesHandler>.Instance;

    // A repo that echoes the batch it is handed as its "new" set, and records each call's batch.
    private static (IArticleRepository repo, List<List<Article>> batches, List<Article> inserted)
        EchoRepo()
    {
        var repo = Substitute.For<IArticleRepository>();
        var batches = new List<List<Article>>();
        var inserted = new List<Article>();
        repo.InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var batch = ci.Arg<IEnumerable<Article>>().ToList();
                lock (batches)
                {
                    batches.Add(batch);
                    inserted.AddRange(batch);
                }
                return Task.FromResult<IEnumerable<Article>>(batch);
            });
        return (repo, batches, inserted);
    }

    // ── Per-source pipeline + aggregation ──────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_When_TwoReaders_ShouldInsertPerSource_And_PublishEachNew()
    {
        var a1 = Article.New("A1", "C1", "https://example.com/1", "RSS", "rss");
        var a2 = Article.New("A2", "C2", "https://example.com/2", "RSS", "rss");
        var a3 = Article.New("A3", "C3", "https://example.com/3", "API", "api");

        var rss = Substitute.For<ISourceReader>();
        rss.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IEnumerable<Article>)[a1, a2]);
        var api = Substitute.For<ISourceReader>();
        api.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IEnumerable<Article>)[a3]);

        var (repo, batches, _) = EchoRepo();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler([rss, api], repo, bus, Logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        // Each source inserts its OWN batch (1 call each, distinct batches), not one merged batch.
        await repo.Received(2).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
        batches.Should().Contain(b => b.SequenceEqual(new[] { a1, a2 }));
        batches.Should().Contain(b => b.SequenceEqual(new[] { a3 }));

        // Result is the cross-source sum.
        result.Retrieved.Should().Be(3);
        result.New.Should().Be(3);

        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == a1.Id), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == a2.Id), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == a3.Id), Arg.Any<CancellationToken>());
    }

    // ── Per-source cap (decision 7): no shared budget, no global total cap ───────────────

    [Fact]
    public async Task HandleAsync_UsesPerSourceCap_AndInsertsAllFromAnOverflowingSource()
    {
        // 100 articles from one source, cap = 10: the source still inserts all 100 (the cap is
        // per-source, not a global budget), and FetchAsync is called with the raw cap, not a
        // decrementing "remaining".
        var many = Enumerable.Range(1, 100)
            .Select(i => Article.New($"A{i}", "C", $"https://example.com/{i}", "RSS", "rss")).ToList();
        var r1 = Substitute.For<ISourceReader>();
        r1.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IEnumerable<Article>)many);
        var r2 = Substitute.For<ISourceReader>();
        r2.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IEnumerable<Article>)[a0()]);

        var (repo, _, _) = EchoRepo();
        var handler = new CollectArticlesHandler([r1, r2], repo, Substitute.For<IPublishEndpoint>(), Logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(10), CancellationToken.None);

        await r1.Received(1).FetchAsync(10, Arg.Any<CancellationToken>());
        await r2.Received(1).FetchAsync(10, Arg.Any<CancellationToken>());
        result.Retrieved.Should().Be(101);
        result.New.Should().Be(101);
    }

    private static Article a0() => Article.New("zero", "C0", "https://example.com/0", "RSS", "rss");

    // ── Empty batch: no repo call, no publish ───────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_When_SourceReturnsEmpty_ShouldNotCallRepo_NorPublish()
    {
        var r = Substitute.For<ISourceReader>();
        r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IEnumerable<Article>)[]);
        var (repo, _, _) = EchoRepo();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler([r], repo, bus, Logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        result.Retrieved.Should().Be(0);
        result.New.Should().Be(0);
        await repo.DidNotReceive().InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
        await bus.DidNotReceiveWithAnyArgs().Publish(Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    // ── Isolation: one source failing must not abort or delay the others ─────────────────

    [Fact]
    public async Task HandleAsync_When_OneReaderThrows_ShouldStillCollect_TheHealthySources()
    {
        var good = Article.New("Good", "C", "https://example.com/good", "RSS", "rss");
        var goodReader = Substitute.For<ISourceReader>();
        goodReader.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IEnumerable<Article>)[good]);

        var badReader = Substitute.For<ISourceReader>();
        badReader.When(x => x.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
            .Throws(new HttpRequestException("429 Too Many Requests"));

        var (repo, _, inserted) = EchoRepo();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = new CollectArticlesHandler([goodReader, badReader], repo, bus, Logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        result.Retrieved.Should().Be(1);
        result.New.Should().Be(1);
        inserted.Should().ContainSingle().Which.Id.Should().Be(good.Id);
        await goodReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await badReader.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        // Only the healthy source produced a batch to insert.
        await repo.Received(1).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_When_AllReadersThrow_ShouldReturnZero_AndNotCallRepo()
    {
        var readers = new List<ISourceReader>();
        for (var i = 0; i < 3; i++)
        {
            var r = Substitute.For<ISourceReader>();
            r.When(x => x.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
                .Throws(new HttpRequestException("429 Too Many Requests"));
            readers.Add(r);
        }

        var (repo, _, _) = EchoRepo();
        var handler = new CollectArticlesHandler(readers, repo, Substitute.For<IPublishEndpoint>(), Logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        result.Retrieved.Should().Be(0);
        result.New.Should().Be(0);
        await repo.DidNotReceive().InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
    }

    // ── Concurrency bound ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_WithMaxParallelTwo_ShouldBoundConcurrency_ToTwo()
    {
        // Five sources, 50 ms each, cap 2: at most two fetches overlap.
        int active = 0, peak = 0;
        var readers = Enumerable.Range(0, 5).Select(_ =>
        {
            var r = Substitute.For<ISourceReader>();
            r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(async ci =>
                {
                    var ct = ci.Arg<CancellationToken>();
                    var now = Interlocked.Increment(ref active);
                    Bump(ref peak, now);
                    try { await Task.Delay(50, ct); }
                    finally { Interlocked.Decrement(ref active); }
                    return (IEnumerable<Article>)[];
                });
            return r;
        }).ToList();

        var handler = new CollectArticlesHandler(readers, Substitute.For<IArticleRepository>(),
            Substitute.For<IPublishEndpoint>(), Logger);

        await handler.HandleAsync(new CollectArticlesCommand(2000, 2), CancellationToken.None);

        Volatile.Read(ref peak).Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public async Task HandleAsync_WithMaxParallelOne_ShouldRunSequentially()
    {
        int active = 0, peak = 0;
        var readers = Enumerable.Range(0, 4).Select(_ =>
        {
            var r = Substitute.For<ISourceReader>();
            r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(async ci =>
                {
                    var ct = ci.Arg<CancellationToken>();
                    var now = Interlocked.Increment(ref active);
                    Bump(ref peak, now);
                    try { await Task.Delay(30, ct); }
                    finally { Interlocked.Decrement(ref active); }
                    return (IEnumerable<Article>)[];
                });
            return r;
        }).ToList();

        var handler = new CollectArticlesHandler(readers, Substitute.For<IArticleRepository>(),
            Substitute.For<IPublishEndpoint>(), Logger);

        await handler.HandleAsync(new CollectArticlesCommand(2000, 1), CancellationToken.None);

        Volatile.Read(ref peak).Should().Be(1);
    }

    private static void Bump(ref int peak, int candidate)
    {
        int observed = Volatile.Read(ref peak);
        while (candidate > observed)
        {
            if (Interlocked.CompareExchange(ref peak, candidate, observed) == observed)
                return;
            observed = Volatile.Read(ref peak);
        }
    }

    // ── Cancellation propagation ─────────────────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_When_Cancelled_ShouldThrowOperationCanceled()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = Substitute.For<ISourceReader>();
        r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IEnumerable<Article>)[a0()]);

        var handler = new CollectArticlesHandler([r], Substitute.For<IArticleRepository>(),
            Substitute.For<IPublishEndpoint>(), Logger);

        Func<Task> act = () => handler.HandleAsync(new CollectArticlesCommand(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Thread-safe aggregation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_When_TenReadersThreeArticles_ShouldAggregateThirty()
    {
        var readers = Enumerable.Range(0, 10).Select(_ =>
        {
            var r = Substitute.For<ISourceReader>();
            r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns((IEnumerable<Article>)[
                Article.New("A", "C", "https://example.com/x", "RSS", "rss"),
                Article.New("B", "C", "https://example.com/y", "RSS", "rss"),
                Article.New("C", "C", "https://example.com/z", "RSS", "rss")
            ]);
            return r;
        }).ToList();

        var handler = new CollectArticlesHandler(readers, EchoRepo().repo,
            Substitute.For<IPublishEndpoint>(), Logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(2000, 2), CancellationToken.None);

        result.Retrieved.Should().Be(30);
        result.New.Should().Be(30);
    }
}
