using NetJournal.Collector.Domain.ValueObjects;
using Polly;
using Polly.Retry;
using System.Net.Http;
using System.Threading.RateLimiting;

namespace NetJournal.Collector.Infrastructure.RateLimiting;

public static class RateLimiterFactory
{
    public static ResiliencePipeline Create(SourceConfig config)
    {
        var permitLimit = config.RateLimit > 0 ? config.RateLimit : 10;

        return new ResiliencePipelineBuilder()
            // Retry transient upstream failures — chiefly a 429 "Too Many Requests" from a
            // rate-limited feed (any HttpRequestException covers 429, 5xx and network/timeout
            // blips) — with exponential backoff, so a single rate-limit window does not abort
            // the whole cycle. Bounded: a genuinely broken feed exhausts the attempts and is
            // then isolated by the handler. Non-HTTP errors (e.g. an oversize feed ->
            // InvalidDataException) are NOT retried: they would fail identically each attempt.
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 5,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromSeconds(2),
                ShouldHandle = new PredicateBuilder().Handle<HttpRequestException>()
            })
            .AddTimeout(TimeSpan.FromSeconds(30))
            .AddConcurrencyLimiter(
                new ConcurrencyLimiterOptions
                {
                    PermitLimit = permitLimit,
                    QueueLimit = 10
                })
            .Build();
    }
}
