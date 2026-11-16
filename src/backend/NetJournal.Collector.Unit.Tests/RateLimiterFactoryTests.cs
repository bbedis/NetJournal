using FluentAssertions;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.RateLimiting;
using Polly;
using System.Net.Http;
using System.Threading;

namespace NetJournal.Collector.Unit.Tests;

// The reader resilience pipeline must absorb transient upstream failures — chiefly a
// 429 "Too Many Requests" from a rate-limited feed — instead of letting one rate-limit
// window abort the whole collection cycle. Bounded retry with backoff lets the feed
// recover; a genuinely broken feed exhausts the attempts and is isolated by the handler.
public class RateLimiterFactoryTests
{
    [Fact]
    public async Task Create_ShouldRetryTransientFailures_ThenSucceed()
    {
        var pipeline = RateLimiterFactory.Create(new SourceConfig("rss", "http://x", 10));

        var attempts = 0;
        Func<CancellationToken, ValueTask<int>> op = async _ =>
        {
            attempts++;
            // Fail like a transient 429/network blip on the first two calls, then succeed.
            if (attempts <= 2)
                throw new HttpRequestException("429 Too Many Requests");
            await Task.CompletedTask;
            return 42;
        };

        var result = await pipeline.ExecuteAsync(op, CancellationToken.None);

        result.Should().Be(42);
        attempts.Should().Be(3); // 1 initial + 2 retries
    }

    [Fact]
    public async Task Create_ShouldNotRetryNonTransientExceptions()
    {
        // A non-HTTP failure (e.g. an oversize feed -> InvalidDataException) would fail
        // identically on every attempt, so it must NOT be retried.
        var pipeline = RateLimiterFactory.Create(new SourceConfig("rss", "http://x", 10));

        var attempts = 0;
        Func<CancellationToken, ValueTask> op = async _ =>
        {
            attempts++;
            await Task.CompletedTask;
            throw new InvalidDataException("feed too large");
        };

        Func<Task> act = async () => await pipeline.ExecuteAsync(op, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidDataException>();
        attempts.Should().Be(1); // no retries
    }
}
