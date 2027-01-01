using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Notifications;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Shared.Unit.Tests;

public class BatchCompletionTests
{
    private readonly IArticleRepository _repo = Substitute.For<IArticleRepository>();
    private readonly IPublishEndpoint _publish = Substitute.For<IPublishEndpoint>();

    private Task Notify(Guid? batchId) =>
        BatchCompletion.NotifyIfCompleteAsync(_repo, _publish, NullLogger.Instance, batchId, CancellationToken.None);

    [Fact]
    public async Task NotifyIfComplete_ShouldPublishTheTreatedCount_WhenNothingIsRemaining()
    {
        var batchId = Guid.NewGuid();
        _repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 0, Total: 10));

        await Notify(batchId);

        await _publish.Received(1).Publish(
            Arg.Is<ArticlesBatchIndexed>(m => m.BatchId == batchId && m.TotalCount == 10),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NotifyIfComplete_ShouldStaySilent_WhileRowsAreStillInFlight()
    {
        var batchId = Guid.NewGuid();
        _repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 3, Total: 10));

        await Notify(batchId);

        await _publish.DidNotReceive().Publish(Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NotifyIfComplete_ShouldStaySilent_ForALegacyRowWithNoBatch()
    {
        await Notify(null);

        await _repo.DidNotReceive().CountBatchAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _publish.DidNotReceive().Publish(Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NotifyIfComplete_ShouldStaySilent_WhenTheBatchHoldsNoRows()
    {
        // Defensive: a batch whose inserts all conflicted away holds no rows — there is nothing
        // to announce, and "0 new articles" would be a lie.
        var batchId = Guid.NewGuid();
        _repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 0, Total: 0));

        await Notify(batchId);

        await _publish.DidNotReceive().Publish(Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task NotifyIfComplete_ShouldSwallowAPublishFailure()
    {
        var batchId = Guid.NewGuid();
        _repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns(new BatchCounts(Remaining: 0, Total: 5));
        _publish.Publish(Arg.Any<object>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("broker down")));

        var act = () => Notify(batchId);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task NotifyIfComplete_ShouldSwallowACountFailure()
    {
        var batchId = Guid.NewGuid();
        _repo.CountBatchAsync(batchId, Arg.Any<CancellationToken>())
            .Returns<Task<BatchCounts>>(_ => throw new InvalidOperationException("db down"));

        var act = () => Notify(batchId);

        await act.Should().NotThrowAsync();
        await _publish.DidNotReceive().Publish(Arg.Any<object>(), Arg.Any<CancellationToken>());
    }
}