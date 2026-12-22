using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Collector.Infrastructure.Sources;

// Wires a <see cref="Scraper"/> to a per-source <see cref="ConditionalFetcher"/>: a per-instance
// HttpClient carrying the honest <c>Collector:UserAgent</c>, the shared ETag/cooldown cache, and
// a 429 cooldown cap = the polling interval. The HTTP+state concerns live in the fetcher; the
// scraper keeps only its HTML parse (+ anti-bot jitter).
public sealed class ScraperReaderBuilder(
    IConfiguration config,
    ISourceCacheRepository cache,
    ILoggerFactory loggerFactory,
    Func<SourceConfig, HttpClient>? httpClientFactory = null,
    IMarketProviderUsageRepository? usage = null) : ISourceReaderBuilder
{
    public string SourceType => "scraper";

    public ISourceReader Build(SourceConfig sourceConfig)
    {
        var userAgent = config.GetValue("Collector:UserAgent", SourceHttp.DefaultUserAgent);
        var http = httpClientFactory?.Invoke(sourceConfig) ?? SourceHttp.Create(userAgent);
        var fetcher = new ConditionalFetcher(
            http,
            cache,
            sourceConfig,
            loggerFactory.CreateLogger<ConditionalFetcher>(),
            maxRetryAfter: ResolveMaxRetryAfter(),
            usage: usage);
        return new Scraper(sourceConfig.Url, sourceConfig.Name, sourceConfig, fetcher);
    }

    // The 429 cooldown cap = the polling interval (same minutes>hours precedence as the
    // worker): a malformed huge Retry-After is capped at one cycle, never weeks.
    private TimeSpan ResolveMaxRetryAfter()
    {
        var minutes = config.GetValue<int>("Collector:PollingIntervalMinutes", 0);
        var hours = config.GetValue<int>("Collector:PollingIntervalHours", 6);
        return minutes > 0 ? TimeSpan.FromMinutes(minutes) : TimeSpan.FromHours(hours);
    }
}
