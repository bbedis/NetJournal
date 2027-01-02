using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.IndexReconciler.Worker;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Notifications;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using Xunit;

namespace NetJournal.IndexReconciler.Unit.Tests;

public class ReconcileWorkerTests
{
    private static Article Make(string status, string metadata = "{}", Guid? batchId = null) => new(
        Guid.NewGuid(), "t", "content", "https://example.com", "Test", "rss", null,
        DateTime.UtcNow, status, JsonDocument.Parse(metadata), DateTime.UtcNow, DateTime.UtcNow,
        batchId);

    // Scope validation is ON here because that is the check that rejected the first build of this
    // worker: MassTransit registers IPublishEndpoint SCOPED and a BackgroundService is a singleton,
    // so taking the publisher in the constructor fails the host at Build() time. Constructing the
    // worker through a validated provider makes any return of that combination fail here instead.
    private static IServiceScopeFactory ScopesFor(IPublishEndpoint publisher)
    {
        var services = new ServiceCollection();
        services.AddScoped<IPublishEndpoint>(_ => publisher);
        return services
            .BuildServiceProvider(validateScopes: true)
            .GetRequiredService<IServiceScopeFactory>();
    }

    private static ReconcileWorker Worker(
        IArticleRepository repo,
        ISearchRepository search,
        IPublishEndpoint? publisher = null) =>
        new(repo, search, ScopesFor(publisher ?? Substitute.For<IPublishEndpoint>()),
            Substitute.For<IConfiguration>(),
            Substitute.For<IHostApplicationLifetime>(), NullLogger<ReconcileWorker>.Instance);

    [Fact]
    public async Task ReconcileAsync_ShouldReIndex_RowTheIndexDoesNotHold()
    {
        // The facets are the point: the repair must write the document the row already describes,
        // not an empty one. If the metadata were dropped the row would come back searchable but
        // faceted-free — a silent downgrade of curated data.
        var missing = Make("indexed", """{"Companies":["Reuters"],"Tags":["oil"]}""");
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("annotated", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        repo.GetByStatusAsync("indexed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { missing });

        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(true);
        search.GetByIdAsync(missing.Id.ToString(), Arg.Any<CancellationToken>())
            .Returns((Article?)null);

        var repaired = await Worker(repo, search).ReconcileAsync(50, CancellationToken.None);

        repaired.Should().Be(1);
        await search.Received(1).IndexAsync(
            Arg.Is<Article>(a => a.Id == missing.Id
                && a.Metadata.RootElement.ToString() == missing.Metadata.RootElement.ToString()),
            Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Id == missing.Id && a.Status == "indexed"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_ShouldSkip_RefusedRow_AndKeepRepairingTheRest()
    {
        // A document the cluster refuses — a partial eventDate the LLM extracted, say — must not
        // halt the sweep. The refused row keeps its status for the next pass; every row after it is
        // still repaired. Observed for real on 2026-12-24: one bad row stopped the whole pass and
        // the corpus never finished rebuilding.
        var refused = Make("annotated");
        var good = Make("annotated");
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("annotated", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { refused, good });
        repo.GetByStatusAsync("indexed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());

        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(true);
        search.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((Article?)null);
        search.When(x => x.IndexAsync(Arg.Is<Article>(a => a.Id == refused.Id), Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("mapper_parsing_exception"));

        var repaired = await Worker(repo, search).ReconcileAsync(50, CancellationToken.None);

        repaired.Should().Be(1);
        // The refused row must NOT be recorded as indexed: that would claim a document that never
        // landed, which is the bug the Indexer's own status fix closed.
        await repo.DidNotReceive().UpdateAsync(
            Arg.Is<Article>(a => a.Id == refused.Id), Arg.Any<CancellationToken>());
        await repo.Received(1).UpdateAsync(
            Arg.Is<Article>(a => a.Id == good.Id && a.Status == "indexed"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_ShouldLeave_RowTheIndexDoesHold()
    {
        var present = Make("indexed");
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { present });

        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(true);
        search.GetByIdAsync(present.Id.ToString(), Arg.Any<CancellationToken>()).Returns(present);

        var repaired = await Worker(repo, search).ReconcileAsync(50, CancellationToken.None);

        repaired.Should().Be(0);
        await search.DidNotReceive().IndexAsync(Arg.Any<Article>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().UpdateAsync(Arg.Any<Article>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_ShouldReIndexNothing_WhenOpenSearchIsUnreachable()
    {
        // The dangerous case: an outage makes every lookup fail, and "the lookup failed" is not
        // "the document is missing". Repairing here would rewrite the whole corpus because a
        // cluster was briefly down.
        var repo = Substitute.For<IArticleRepository>();
        var search = Substitute.For<ISearchRepository>();
        // Same shape as the retry tests: Throws sits on the When() specification, not on the
        // returned Task<bool>.
        search.When(x => x.IndexExistsAsync(Arg.Any<CancellationToken>()))
            .Do(_ => throw new InvalidOperationException("connection refused"));

        var repaired = await Worker(repo, search).ReconcileAsync(50, CancellationToken.None);

        repaired.Should().Be(0);
        await repo.DidNotReceive().GetByStatusAsync(
            Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().UpdateAsync(Arg.Any<Article>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_ShouldReIndexEverything_WhenTheIndexIsGone()
    {
        // Index missing is a different fact from OpenSearch being down: every row is by
        // definition absent, so all of them are written back.
        var rows = new[] { Make("annotated"), Make("indexed") };
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(rows);

        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(false);

        var repaired = await Worker(repo, search).ReconcileAsync(50, CancellationToken.None);

        repaired.Should().Be(4); // two statuses x two rows
        await search.Received(4).IndexAsync(Arg.Any<Article>(), Arg.Any<CancellationToken>());
        await repo.Received(4).UpdateAsync(
            Arg.Is<Article>(a => a.Status == "indexed"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_WhenTheRepairedRowCompletesItsBatch_ShouldPublish_TheBatch()
    {
        // The stalled batch: the annotator died after committing "annotated" but before publishing,
        // so the Indexer never saw these rows and remaining stayed above zero all night. Repairing
        // the last row here is what drives it to zero — without the check the browser is never told.
        var batchId = Guid.NewGuid();
        var stalled = Make("annotated", batchId: batchId);
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("annotated", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { stalled });
        repo.GetByStatusAsync("indexed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 0, Total: 3));

        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(true);
        search.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((Article?)null);

        var publisher = Substitute.For<IPublishEndpoint>();
        var repaired = await Worker(repo, search, publisher).ReconcileAsync(50, CancellationToken.None);

        repaired.Should().Be(1);
        await publisher.Received(1).Publish(
            Arg.Is<ArticlesBatchIndexed>(m => m.BatchId == batchId && m.TotalCount == 3),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_WhenTheBatchStillHasRows_ShouldNotPublish()
    {
        // The repair is not the last one, so announcing would tell the browser about a batch that
        // is still short of its articles.
        var batchId = Guid.NewGuid();
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("annotated", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { Make("annotated", batchId: batchId) });
        repo.GetByStatusAsync("indexed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 2, Total: 3));

        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(true);
        search.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((Article?)null);

        var publisher = Substitute.For<IPublishEndpoint>();
        await Worker(repo, search, publisher).ReconcileAsync(50, CancellationToken.None);

        await publisher.DidNotReceive().Publish(
            Arg.Any<ArticlesBatchIndexed>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReconcileAsync_ShouldNeverTouch_Skipped_OrPending_Rows()
    {
        // "skipped" was never indexed, so its absence proves nothing; repairing it would index a
        // body-less link that was deliberately left out. "pending_annotation" is still in flight.
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        var search = Substitute.For<ISearchRepository>();
        search.IndexExistsAsync(Arg.Any<CancellationToken>()).Returns(true);

        await Worker(repo, search).ReconcileAsync(50, CancellationToken.None);

        await repo.DidNotReceive().GetByStatusAsync("skipped", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().GetByStatusAsync("pending_annotation", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().GetByStatusAsync("failed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
    }
}