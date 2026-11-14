using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Annotator.Worker;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using Xunit;

namespace NetJournal.Annotator.Unit.Tests;

public class RetryAnnotateWorkerTests
{
    private static Article Make(string status, Guid id) => new(
        id, "t", "content", "https://example.com", "Test", "rss", null,
        DateTime.UtcNow, status, JsonDocument.Parse("{}"), DateTime.UtcNow, DateTime.UtcNow);

    [Fact]
    public async Task SweepAsync_ShouldReAnnounce_StalePending_And_Failed_Articles()
    {
        var pending = Make("pending_annotation", Guid.NewGuid());
        var failed = Make("failed", Guid.NewGuid());

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("pending_annotation", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { pending });
        repo.GetByStatusAsync("failed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { failed });

        var publish = Substitute.For<IPublishEndpoint>();
        var worker = new RetryAnnotateWorker(
            repo, publish, Substitute.For<IConfiguration>(), NullLogger<RetryAnnotateWorker>.Instance);

        var swept = await worker.SweepAsync(TimeSpan.FromMinutes(15), 50, CancellationToken.None);

        swept.Should().Be(2);
        await publish.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == pending.Id), Arg.Any<CancellationToken>());
        await publish.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == failed.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SweepAsync_ShouldIsolate_PerRow_PublishFailure()
    {
        var ok = Make("failed", Guid.NewGuid());
        var boom = Make("failed", Guid.NewGuid());

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("pending_annotation", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        repo.GetByStatusAsync("failed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { ok, boom });

        var publish = Substitute.For<IPublishEndpoint>();
        // The second row's publish throws; the first must still have been published.
        publish.When(x => x.Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == boom.Id), Arg.Any<CancellationToken>()))
            .Throws(new InvalidOperationException("broker blip"));

        var worker = new RetryAnnotateWorker(
            repo, publish, Substitute.For<IConfiguration>(), NullLogger<RetryAnnotateWorker>.Instance);

        var swept = await worker.SweepAsync(TimeSpan.FromMinutes(15), 50, CancellationToken.None);

        swept.Should().Be(1);
        await publish.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == ok.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SweepAsync_ShouldPass_Cutoff_And_Batch_To_Repo()
    {
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        var publish = Substitute.For<IPublishEndpoint>();
        var worker = new RetryAnnotateWorker(
            repo, publish, Substitute.For<IConfiguration>(), NullLogger<RetryAnnotateWorker>.Instance);

        var window = TimeSpan.FromMinutes(15);
        var cutoff = DateTime.UtcNow - window;

        await worker.SweepAsync(window, 42, CancellationToken.None);

        // Both retry statuses are drained, with the same age cutoff and batch size.
        await repo.Received(1).GetByStatusAsync("pending_annotation", 42, Arg.Is<DateTime?>(d => d.HasValue && Math.Abs((d.Value - cutoff).TotalSeconds) < 5), Arg.Any<CancellationToken>());
        await repo.Received(1).GetByStatusAsync("failed", 42, Arg.Is<DateTime?>(d => d.HasValue && Math.Abs((d.Value - cutoff).TotalSeconds) < 5), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SweepAsync_ShouldNotSweep_Terminal_Statuses()
    {
        // "skipped" (body-less) and "annotated" are terminal: the sweep must never re-drive them,
        // otherwise a skipped row loops forever and annotated rows are re-annotated every tick.
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        var publish = Substitute.For<IPublishEndpoint>();
        var worker = new RetryAnnotateWorker(
            repo, publish, Substitute.For<IConfiguration>(), NullLogger<RetryAnnotateWorker>.Instance);

        await worker.SweepAsync(TimeSpan.FromMinutes(15), 50, CancellationToken.None);

        await repo.DidNotReceive().GetByStatusAsync("skipped", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().GetByStatusAsync("annotated", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
    }
}
