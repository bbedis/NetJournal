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
/// Each entry below was verified against the LIVE API (field names read off a real response, not
/// a docs page): marketaux/finnhub/guardian/newsdata on 2026-12-20, newsapi/mediastack/thenewsapi
/// on 2026-12-26. Three researched providers are deliberately absent:
/// <list type="bullet">
/// <item><b>alphavantage</b> — <c>NEWS_SENTIMENT</c> answers <c>"This is a premium endpoint"</c>
/// on a free key, so there is nothing to parse;</item>
/// <item><b>gdelt</b> — its endpoint rate-limits this network before returning any article, so
/// the field names could not be observed. Adding it on a remembered shape would be a guess.</item>
/// <item><b>currentsapi</b> — its key is rejected with <c>401 Invalid token</c> (observed
/// 2026-12-26), so no field could be read. Re-probe once the key is replaced.</item>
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

    /// <summary>
    /// How a provider wants its credential presented. Exactly one per provider, because the two
    /// are mutually exclusive: appending the key to the URL and sending it as a header are
    /// different requests, and a provider that accepts only one answers the other with an auth
    /// error that looks like a bad key. currentsapi is the first header provider — it returns
    /// <c>401 Invalid token</c> to <c>?apiKey=</c> and works only with <c>Authorization: Bearer</c>.
    /// </summary>
    private abstract record NewsAuth
    {
        /// <summary>Key appended to the request URL as <c>?&lt;Param&gt;=&lt;key&gt;</c>.</summary>
        public sealed record Query(string Param) : NewsAuth;

        /// <summary>Key sent as <c>Authorization: Bearer &lt;key&gt;</c>.</summary>
        public sealed record Bearer : NewsAuth;
    }

    private sealed record ProviderSpec(NewsShape Shape, string KeyEnv, NewsAuth Auth);

    private static readonly IReadOnlyDictionary<string, ProviderSpec> Providers =
        new Dictionary<string, ProviderSpec>(StringComparer.OrdinalIgnoreCase)
        {
            // title / description / snippet / url / published_at / source / entities
            ["marketaux"] = new(
                new NewsShape(["data"], "title", "url", ["snippet", "description"], "source", "published_at"),
                "MARKETAUX_API_KEY", new NewsAuth.Query("api_token")),

            // Root array: headline / summary / url / datetime (unix) / source
            ["finnhub"] = new(
                new NewsShape([], "headline", "url", ["summary"], "source", "datetime"),
                "FINNHUB_API_KEY", new NewsAuth.Query("token")),

            // response.results: webTitle / webUrl / webPublicationDate / fields.body
            ["guardian"] = new(
                new NewsShape(["response", "results"], "webTitle", "webUrl",
                    ["fields.body", "fields.trailText"]),
                "GUARDIAN_API_KEY", new NewsAuth.Query("api-key")),

            // results: title / link / pubDate / description / source_name.
            // "content" is deliberately NOT read: the free tier answers it with the literal
            // string "ONLY AVAILABLE IN PAID PLANS", which would be stored as the article body.
            ["newsdata"] = new(
                new NewsShape(["results"], "title", "link", ["description"], "source_name", "pubDate"),
                "NEWDATA_API_KEY", new NewsAuth.Query("apikey")),

            // Verified live 2026-12-26. "source" is an OBJECT here ({id, name}), unlike the two
            // below — hence the dotted "source.name". "content" is real body text on this key
            // (observed, not assumed), so it wins over the shorter "description".
            ["newsapi"] = new(
                new NewsShape(["articles"], "title", "url", ["content", "description"], "source.name", "publishedAt"),
                "NEWSAPI_API_KEY", new NewsAuth.Query("apiKey")),

            // Verified live 2026-12-26. Root "data"; "source" is a plain string. No body field
            // beyond "description" — mediastack returns no full-text on this tier.
            ["mediastack"] = new(
                new NewsShape(["data"], "title", "url", ["description"], "source", "published_at"),
                "MEDIASTACK_API_KEY", new NewsAuth.Query("access_key")),

            // Verified live 2026-12-26. Root "data"; "source" is a plain string. "snippet" is the
            // longer of the two text fields and carries the article context the LLM wants.
            ["thenewsapi"] = new(
                new NewsShape(["data"], "title", "url", ["snippet", "description"], "source", "published_at"),
                "THENEWSAPI_API_KEY", new NewsAuth.Query("api_token")),

            // Verified live 2026-12-26 with a Bearer header. Root "news" (NOT "data"/"articles");
            // "published" is "YYYY-MM-DD HH:MM:SS +0000", which the tolerant date parse covers.
            // There is NO source field, so Source is null and the configured source name is what
            // the generated article cites — this API names the publisher nowhere in the item.
            ["currentsapi"] = new(
                new NewsShape(["news"], "title", "url", ["description"], Source: null, Date: "published"),
                "CURRENTSAPI_API_KEY", new NewsAuth.Bearer()),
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
            // against the unkeyed config.Url. Which half carries it depends on the provider's
            // auth: a query-param provider gets a keyed URL and no header, a Bearer provider gets
            // the bare URL and the header. Exactly one is ever set.
            requestUrl: spec.Auth is NewsAuth.Query q ? WithKey(sourceConfig.Url, q.Param, apiKey) : sourceConfig.Url,
            authHeaderValue: spec.Auth is NewsAuth.Bearer ? $"Bearer {apiKey}" : null,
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