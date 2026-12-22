using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Wires a <see cref="NewsReader"/> to a per-source <see cref="ConditionalFetcher"/>, the same
/// way <see cref="ApiReaderBuilder"/> does. What it adds is the credential: the env var NAME is
/// resolved from IConfiguration and appended to the request URL only, never to
/// <c>SourceConfig.Url</c>, because that value is the <c>source_cache</c> key and would otherwise
/// persist the secret into Postgres and into every log line.
///
/// Each entry below was verified against the LIVE API on 2026-12-20 (field names read off a real
/// response, not a docs page). Two researched providers are deliberately absent:
/// <list type="bullet">
/// <item><b>alphavantage</b> — <c>NEWS_SENTIMENT</c> answers <c>"This is a premium endpoint"</c>
/// on a free key, so there is nothing to parse;</item>
/// <item><b>gdelt</b> — its endpoint rate-limits this network before returning any article, so
/// the field names could not be observed. Adding it on a remembered shape would be a guess.</item>
/// </list>
/// An unlisted provider throws, so a mis-seeded row fails loudly instead of collecting nothing.
/// </summary>
public sealed class NewsReaderBuilder(
    IConfiguration config,
    ISourceCacheRepository cache,
    ILoggerFactory loggerFactory,
    Func<SourceConfig, HttpClient>? httpClientFactory = null,
    IMarketProviderUsageRepository? usage = null) : ISourceReaderBuilder
{
    public string SourceType => "news";

    private sealed record ProviderSpec(NewsShape Shape, string KeyEnv, string KeyParam);

    private static readonly IReadOnlyDictionary<string, ProviderSpec> Providers =
        new Dictionary<string, ProviderSpec>(StringComparer.OrdinalIgnoreCase)
        {
            // title / description / snippet / url / published_at / source / entities
            ["marketaux"] = new(
                new NewsShape(["data"], "title", "url", ["snippet", "description"], "source", "published_at"),
                "MARKETAUX_API_KEY", "api_token"),

            // Root array: headline / summary / url / datetime (unix) / source
            ["finnhub"] = new(
                new NewsShape([], "headline", "url", ["summary"], "source", "datetime"),
                "FINNHUB_API_KEY", "token"),

            // response.results: webTitle / webUrl / webPublicationDate / fields.body
            ["guardian"] = new(
                new NewsShape(["response", "results"], "webTitle", "webUrl",
                    ["fields.body", "fields.trailText"]),
                "GUARDIAN_API_KEY", "api-key"),

            // results: title / link / pubDate / description / source_name.
            // "content" is deliberately NOT read: the free tier answers it with the literal
            // string "ONLY AVAILABLE IN PAID PLANS", which would be stored as the article body.
            ["newsdata"] = new(
                new NewsShape(["results"], "title", "link", ["description"], "source_name", "pubDate"),
                "NEWDATA_API_KEY", "apikey"),
        };

    public ISourceReader Build(SourceConfig sourceConfig)
    {
        if (sourceConfig.Provider is not { } name || !Providers.TryGetValue(name, out var spec))
            throw new ArgumentException(
                $"Unknown news provider: '{sourceConfig.Provider ?? "<none>"}'. " +
                $"Known: {string.Join(", ", Providers.Keys)}.",
                nameof(sourceConfig));

        var apiKey = config[spec.KeyEnv];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(
                $"News provider '{name}' needs {spec.KeyEnv}, which is not configured.");

        var userAgent = config.GetValue("Collector:UserAgent", SourceHttp.DefaultUserAgent);
        var http = httpClientFactory?.Invoke(sourceConfig) ?? SourceHttp.Create(userAgent);
        var fetcher = new ConditionalFetcher(
            http,
            cache,
            sourceConfig,
            loggerFactory.CreateLogger<ConditionalFetcher>(),
            maxRetryAfter: ResolveMaxRetryAfter(),
            // The credential rides on the request only; the fetcher keeps caching and logging
            // against the unkeyed config.Url.
            requestUrl: WithKey(sourceConfig.Url, spec.KeyParam, apiKey),
            usage: usage);

        return new NewsReader(name, spec.Shape, sourceConfig.Name, fetcher);
    }

    private static string WithKey(string url, string keyParam, string apiKey)
        => $"{url}{(url.Contains('?') ? "&" : "?")}{keyParam}={Uri.EscapeDataString(apiKey)}";

    // Same minutes>hours precedence as the other builders: a malformed huge Retry-After is capped
    // at one polling cycle, never weeks.
    private TimeSpan ResolveMaxRetryAfter()
    {
        var minutes = config.GetValue<int>("Collector:PollingIntervalMinutes", 0);
        var hours = config.GetValue<int>("Collector:PollingIntervalHours", 6);
        return minutes > 0 ? TimeSpan.FromMinutes(minutes) : TimeSpan.FromHours(hours);
    }
}