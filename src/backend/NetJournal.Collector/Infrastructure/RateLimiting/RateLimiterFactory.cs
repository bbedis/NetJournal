using NetJournal.Collector.Domain.ValueObjects;
using Polly;
using Polly.RateLimiting; // The namespace for the Polly strategy
using System.Threading.RateLimiting; // The namespace for ConcurrencyLimiterOptions
using Polly.Retry; // The namespace for RetryStrategyOptions

namespace NetJournal.Collector.Infrastructure.RateLimiting;

public static class RateLimiterFactory
{
    public static ResiliencePipeline Create(SourceConfig config)
    {
        return new ResiliencePipelineBuilder()
            .AddConcurrencyLimiter(
                new ConcurrencyLimiterOptions
                {
                    PermitLimit = config.RateLimit,
                    QueueLimit = 10
                })
            .Build();
    }

    public static ResiliencePipeline CreateRetry()
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromSeconds(1)
            })
            .Build();
    }
}
