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
using NetJournal.Annotator.Retry.Worker;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using Xunit;

namespace NetJournal.Annotator.Retry.Unit.Tests;

public class RetryAnnotateWorkerTests
{
    private static Article Make(string status, Guid id) => new(
        id, "t", "content", "https://example.com", "Test", "rss", null,
        DateTime.UtcNow, status, JsonDocument.Parse("{}"), DateTime.UtcNow, DateTime.UtcNow);

    [Fact]
    public async Task SweepAsync_ShouldReAnnounce_StalePending_Articles()
    {
        var pending = Make("pending_annotation", Guid.NewGuid());

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("pending_annotation", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { pending });

        var publish = Substitute.For<IPublishEndpoint>();
        var worker = new RetryAnnotateWorker(
            repo, Substitute.For<IServiceScopeFactory>(), Substitute.For<IConfiguration>(),
            Substitute.For<IHostApplicationLifetime>(), NullLogger<RetryAnnotateWorker>.Instance);

        var swept = await worker.SweepAsync(TimeSpan.FromMinutes(15), 50, publish, CancellationToken.None);

        swept.Should().Be(1);
        await publish.Received(1).Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == pending.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SweepAsync_ShouldIsolate_PerRow_PublishFailure()
    {
        var ok = Make("pending_annotation", Guid.NewGuid());
        var boom = Make("pending_annotation", Guid.NewGuid());

        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync("pending_annotation", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(new[] { ok, boom });

        var publish = Substitute.For<IPublishEndpoint>();
        // The second row's publish throws; the first must still have been published.
        publish.When(x => x.Publish(Arg.Is<ArticleCollected>(m => m.ArticleId == boom.Id), Arg.Any<CancellationToken>()))
            .Throws(new InvalidOperationException("broker blip"));

        var worker = new RetryAnnotateWorker(
            repo, Substitute.For<IServiceScopeFactory>(), Substitute.For<IConfiguration>(),
            Substitute.For<IHostApplicationLifetime>(), NullLogger<RetryAnnotateWorker>.Instance);

        var swept = await worker.SweepAsync(TimeSpan.FromMinutes(15), 50, publish, CancellationToken.None);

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
            repo, Substitute.For<IServiceScopeFactory>(), Substitute.For<IConfiguration>(),
            Substitute.For<IHostApplicationLifetime>(), NullLogger<RetryAnnotateWorker>.Instance);

        var window = TimeSpan.FromMinutes(15);
        var cutoff = DateTime.UtcNow - window;

        await worker.SweepAsync(window, 42, publish, CancellationToken.None);

        // The swept status is drained with the age cutoff and the batch size.
        await repo.Received(1).GetByStatusAsync("pending_annotation", 42, Arg.Is<DateTime?>(d => d.HasValue && Math.Abs((d.Value - cutoff).TotalSeconds) < 5), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SweepAsync_ShouldNotSweep_Other_Statuses()
    {
        // "failed" was dropped from the sweep on purpose (a failed row bumps updated_at on every
        // attempt, so it re-entered the window immediately and looped). "skipped" and the terminal
        // "annotated"/"indexed" are done: re-driving them would loop a body-less row forever and
        // re-annotate an article that is already in the index.
        var repo = Substitute.For<IArticleRepository>();
        repo.GetByStatusAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<Article>());
        var publish = Substitute.For<IPublishEndpoint>();
        var worker = new RetryAnnotateWorker(
            repo, Substitute.For<IServiceScopeFactory>(), Substitute.For<IConfiguration>(),
            Substitute.For<IHostApplicationLifetime>(), NullLogger<RetryAnnotateWorker>.Instance);

        await worker.SweepAsync(TimeSpan.FromMinutes(15), 50, publish, CancellationToken.None);

        await repo.DidNotReceive().GetByStatusAsync("failed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().GetByStatusAsync("skipped", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().GetByStatusAsync("annotated", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
        await repo.DidNotReceive().GetByStatusAsync("indexed", Arg.Any<int>(), Arg.Any<DateTime?>(), Arg.Any<CancellationToken>());
    }
}