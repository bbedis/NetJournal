using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using MassTransit;

namespace NetJournal.Collector.Unit.Tests;

// T3.1 / T4.2 — the handler is a BOUNDED PARALLEL per-source pipeline: it reads the registry,
// turns each row into a reader, and runs a complete isolated fetch -> insert -> publish per source
// with a per-source MaxArticles cap (no shared budget). The tests pin that contract: per-source
// batching, per-source cap, empty-batch skipping, isolation, the concurrency bound, cancellation
// propagation, thread-safe aggregation, and — since the registry moved to the database — that a
// row's cadence and provider reach the reader, and that a source which cannot be built is skipped
// for this cycle instead of failing the cycle.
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

    // ── Wiring ────────────────────────────────────────────────────────────────────────────
    // The registry and the factory are plumbing for these tests. An unwired url throws rather than
    // handing back null, so a test can never pass because a source silently never ran.

    private static CollectorSource Row(string url, int? cadenceMinutes = null, Guid? providerId = null)
        => new(Guid.NewGuid(), "rss", url, null, 5, providerId, cadenceMinutes, null, null, true);

    private static CollectArticlesHandler Handler(
        IReadOnlyList<CollectorSource> rows,
        IReadOnlyDictionary<string, ISourceReader> readersByUrl,
        IArticleRepository repo,
        IPublishEndpoint bus,
        IReadOnlyList<MarketProvider>? providers = null,
        List<SourceConfig>? captured = null,
        ILogger<CollectArticlesHandler>? logger = null)
    {
        var registry = Substitute.For<ICollectorSourceRepository>();
        registry.GetEnabledAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<CollectorSource>>(rows));

        var providerRepo = Substitute.For<IMarketProviderRepository>();
        providerRepo.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IEnumerable<MarketProvider>>(providers ?? []));

        var factory = Substitute.For<ISourceReaderFactory>();
        factory.Create(Arg.Any<SourceConfig>()).Returns(ci =>
        {
            var config = ci.Arg<SourceConfig>();
            captured?.Add(config);
            return readersByUrl[config.Url];
        });

        return new CollectArticlesHandler(registry, providerRepo, factory, repo, bus, logger ?? Logger);
    }

    // One row + one reader per supplied reader, at generated distinct urls.
    private static CollectArticlesHandler WithReaders(
        IEnumerable<ISourceReader> readers, IArticleRepository repo, IPublishEndpoint bus,
        IReadOnlyList<MarketProvider>? providers = null,
        List<SourceConfig>? captured = null,
        ILogger<CollectArticlesHandler>? logger = null)
    {
        var list = readers.ToList();
        var rows = list.Select((r, i) => Row($"https://source-{i}.test/feed")).ToList();
        var map = list
            .Select((r, i) => ($"https://source-{i}.test/feed", r))
            .ToDictionary(p => p.Item1, p => p.Item2);
        return Handler(rows, map, repo, bus, providers, captured, logger);
    }

    // ── Per-source pipeline + aggregation ──────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_When_TwoReaders_ShouldInsertPerSource_And_PublishEachNew()
    {
        var a1 = Article.New("A1", "C1", "https://example.com/1", "RSS", "rss");
        var a2 = Article.New("A2", "C2", "https://example.com/2", "RSS", "rss");
        var a3 = Article.New("A3", "C3", "https://example.com/3", "API", "api");

        var rss = ReaderReturning(a1, a2);
        var api = ReaderReturning(a3);

        var (repo, batches, _) = EchoRepo();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = WithReaders([rss, api], repo, bus);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        // Each source inserts its OWN batch (1 call each, distinct batches), not one merged batch.
        // Compared by Id: the handler stamps a cycle BatchId on the way in, so the inserted
        // records are no longer equal to the ones the reader handed over.
        await repo.Received(2).InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
        batches.Should().Contain(b => b.Select(a => a.Id).SequenceEqual(new[] { a1.Id, a2.Id }));
        batches.Should().Contain(b => b.Select(a => a.Id).SequenceEqual(new[] { a3.Id }));

        // Result is the cross-source sum.
        result.Retrieved.Should().Be(3);
        result.New.Should().Be(3);

        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == a1.Id), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == a2.Id), Arg.Any<CancellationToken>());
        await bus.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == a3.Id), Arg.Any<CancellationToken>());
    }

    private static ISourceReader ReaderReturning(params Article[] articles)
    {
        var reader = Substitute.For<ISourceReader>();
        reader.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IEnumerable<Article>)articles);
        return reader;
    }

    // ── Batch stamping (2026-12-31): one cycle = one batch id on every inserted row ──────

    [Fact]
    public async Task HandleAsync_ShouldStampOneBatchId_PerCycle_OnEveryInsertedRow()
    {
        // The completion check counts per batch, so every row a cycle inserts must carry the
        // SAME non-null id — across sources, because the fan-out is parallel.
        var a1 = Article.New("A1", "C1", "https://example.com/1", "RSS", "rss");
        var a2 = Article.New("A2", "C2", "https://example.com/2", "RSS", "rss");

        var (repo, _, inserted) = EchoRepo();
        var handler = WithReaders([ReaderReturning(a1), ReaderReturning(a2)], repo,
            Substitute.For<IPublishEndpoint>());

        await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        inserted.Should().HaveCount(2);
        inserted.Select(a => a.BatchId).Should().OnlyContain(id => id.HasValue);
        inserted.Select(a => a.BatchId).Distinct().Should().ContainSingle();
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
        var r1 = ReaderReturning(many.ToArray());
        var r2 = ReaderReturning(a0());

        var (repo, _, _) = EchoRepo();
        var handler = WithReaders([r1, r2], repo, Substitute.For<IPublishEndpoint>());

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
        var r = ReaderReturning();
        var (repo, _, _) = EchoRepo();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = WithReaders([r], repo, bus);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        result.Retrieved.Should().Be(0);
        result.New.Should().Be(0);
        // Pinned explicitly: a source that was never built would also produce zero, so the
        // assertion above alone cannot tell "empty" from "skipped".
        await r.Received(1).FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().InsertUniqueAsync(Arg.Any<IEnumerable<Article>>(), Arg.Any<CancellationToken>());
        await bus.DidNotReceiveWithAnyArgs().Publish(Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    // ── Isolation: one source failing must not abort or delay the others ─────────────────

    [Fact]
    public async Task HandleAsync_When_OneReaderThrows_ShouldStillCollect_TheHealthySources()
    {
        var good = Article.New("Good", "C", "https://example.com/good", "RSS", "rss");
        var goodReader = ReaderReturning(good);

        var badReader = Substitute.For<ISourceReader>();
        badReader.When(x => x.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
            .Throws(new HttpRequestException("429 Too Many Requests"));

        var (repo, _, inserted) = EchoRepo();
        var bus = Substitute.For<IPublishEndpoint>();

        var handler = WithReaders([goodReader, badReader], repo, bus);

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
        var readers = Enumerable.Range(0, 3).Select(_ =>
        {
            var r = Substitute.For<ISourceReader>();
            r.When(x => x.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()))
                .Throws(new HttpRequestException("429 Too Many Requests"));
            return r;
        });

        var (repo, _, _) = EchoRepo();
        var handler = WithReaders(readers, repo, Substitute.For<IPublishEndpoint>());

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
        var probe = new ConcurrencyProbe();
        var readers = SlowReaders(5, 50, probe);

        var handler = WithReaders(readers, Substitute.For<IArticleRepository>(),
            Substitute.For<IPublishEndpoint>());

        await handler.HandleAsync(new CollectArticlesCommand(2000, 2), CancellationToken.None);

        Volatile.Read(ref probe.Peak).Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public async Task HandleAsync_WithMaxParallelOne_ShouldRunSequentially()
    {
        var probe = new ConcurrencyProbe();
        var readers = SlowReaders(4, 30, probe);

        var handler = WithReaders(readers, Substitute.For<IArticleRepository>(),
            Substitute.For<IPublishEndpoint>());

        await handler.HandleAsync(new CollectArticlesCommand(2000, 1), CancellationToken.None);

        Volatile.Read(ref probe.Peak).Should().Be(1);
    }

    // A ref parameter cannot be captured by a lambda, so the counters live on an object.
    private sealed class ConcurrencyProbe
    {
        public int Active;
        public int Peak;
    }

    private static List<ISourceReader> SlowReaders(int count, int delayMs, ConcurrencyProbe probe)
        => Enumerable.Range(0, count).Select(_ =>
        {
            var r = Substitute.For<ISourceReader>();
            r.FetchAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(async ci =>
                {
                    var ct = ci.Arg<CancellationToken>();
                    var now = Interlocked.Increment(ref probe.Active);
                    Bump(ref probe.Peak, now);
                    try { await Task.Delay(delayMs, ct); }
                    finally { Interlocked.Decrement(ref probe.Active); }
                    return (IEnumerable<Article>)[];
                });
            return r;
        }).ToList();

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
        var r = ReaderReturning(a0());

        var handler = WithReaders([r], Substitute.For<IArticleRepository>(),
            Substitute.For<IPublishEndpoint>());

        Func<Task> act = () => handler.HandleAsync(new CollectArticlesCommand(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Thread-safe aggregation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task HandleAsync_When_TenReadersThreeArticles_ShouldAggregateThirty()
    {
        var readers = Enumerable.Range(0, 10).Select(_ => ReaderReturning(
            Article.New("A", "C", "https://example.com/x", "RSS", "rss"),
            Article.New("B", "C", "https://example.com/y", "RSS", "rss"),
            Article.New("C", "C", "https://example.com/z", "RSS", "rss")));

        var handler = WithReaders(readers, EchoRepo().repo,
            Substitute.For<IPublishEndpoint>());

        var result = await handler.HandleAsync(new CollectArticlesCommand(2000, 2), CancellationToken.None);

        result.Retrieved.Should().Be(30);
        result.New.Should().Be(30);
    }

    // ── T4.2 — the database row reaches the reader ──────────────────────────────────────

    [Fact]
    public async Task SourceFromDatabase_ShouldReachTheReader_WithItsCadence()
    {
        // The row carries the cadence and the provider; the reader is built from both. A cadence
        // that never reached the fetcher would leave a quota-carrying source polled every cycle.
        var marketaux = new MarketProvider(Guid.NewGuid(), "marketaux", "https://m.test",
            "MARKETAUX_API_KEY", null, 25, null, true, CadenceMinutes: 60);
        var configured = Row("https://news.test/a", cadenceMinutes: 240, providerId: marketaux.Id);
        var inherited = Row("https://news.test/b", cadenceMinutes: null, providerId: marketaux.Id);

        var captured = new List<SourceConfig>();
        var handler = Handler(
            [configured, inherited],
            new Dictionary<string, ISourceReader>
            {
                [configured.Url] = ReaderReturning(),
                [inherited.Url] = ReaderReturning(),
            },
            Substitute.For<IArticleRepository>(), Substitute.For<IPublishEndpoint>(),
            providers: [marketaux], captured: captured);

        await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        captured.Should().HaveCount(2);
        captured.Single(c => c.Url == configured.Url).CadenceMinutes.Should().Be(240);
        captured.Single(c => c.Url == configured.Url).Provider.Should().Be("marketaux");
        // The allowance is the provider's, and it is what closes the gate when the key is spent.
        captured.Single(c => c.Url == configured.Url).ProviderId.Should().Be(marketaux.Id);
        captured.Single(c => c.Url == configured.Url).RatePerDay.Should().Be(25);
        // The source's own cadence wins; with none set, the provider's is inherited.
        captured.Single(c => c.Url == inherited.Url).CadenceMinutes.Should().Be(60);
    }

    // ── T4.3 — a source that cannot be built is skipped, loudly ─────────────────────────

    [Fact]
    public async Task ProviderWithoutKey_ShouldSkipTheSource_WithALoudLog()
    {
        // A missing key used to throw while DI resolved, so a misconfigured deployment failed at
        // boot. With the registry in the database it throws per source per cycle; the cycle must
        // survive and the log must say which source was dropped and why.
        var healthy = Row("https://ok.test/feed");
        var broken = Row("https://nokey.test/feed");

        var logger = new CapturingLogger();
        var handler = Handler(
            [healthy, broken],
            new Dictionary<string, ISourceReader> { [healthy.Url] = ReaderReturning(a0()) },
            EchoRepo().repo, Substitute.For<IPublishEndpoint>(), logger: logger);

        var result = await handler.HandleAsync(new CollectArticlesCommand(), CancellationToken.None);

        result.Retrieved.Should().Be(1);
        logger.Warnings.Should().Contain(w => w.Contains("nokey.test") && w.Contains("skipped this cycle"));
    }

    // Captures warnings so "skipped loudly" is asserted rather than assumed.
    private sealed class CapturingLogger : ILogger<CollectArticlesHandler>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }
}