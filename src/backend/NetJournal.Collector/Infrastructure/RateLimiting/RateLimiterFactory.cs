using NetJournal.Collector.Domain.ValueObjects;
using Polly;
using Polly.RateLimiting;
using System.Threading.RateLimiting;
using Polly.Retry;

namespace NetJournal.Collector.Infrastructure.RateLimiting;

public static class RateLimiterFactory
{
    public static ResiliencePipeline Create(SourceConfig config)
    {
        var permitLimit = config.RateLimit > 0 ? config.RateLimit : 10;

        return new ResiliencePipelineBuilder()
            .AddTimeout(TimeSpan.FromSeconds(30))
            .AddConcurrencyLimiter(
                new ConcurrencyLimiterOptions
                {
                    PermitLimit = permitLimit,
                    QueueLimit = 10
                })
            .Build();
    }

    public static ResiliencePipeline CreateRetry()
    {
        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 5,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromSeconds(1)
            })
            .Build();
    }
}
