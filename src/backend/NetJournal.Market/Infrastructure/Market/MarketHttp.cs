namespace NetJournal.Market.Infrastructure.Market;

/// <summary>
/// Builds a per-provider <see cref="HttpClient"/>. Per-instance (not static) on purpose: with
/// a bounded parallel fan-out every provider owns its own client and socket pool, so one
/// provider's stall or 429 cooldown can never leak a connection or a stuck request onto
/// another provider. The honest <c>User-Agent</c> identifies the market collector so a
/// friendly upstream can rate-limit it fairly instead of blocking it as a scraper — same
/// reasoning as the Collector's SourceHttp.
/// </summary>
public static class MarketHttp
{
    public const int DefaultTimeoutSeconds = 30;
    public const string DefaultUserAgent = "NetJournal-Market/1.0 (+mailto:bbedis@gmail.com)";

    public static HttpClient Create(string baseUrl, string userAgent = DefaultUserAgent)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds) };
        http.BaseAddress = new Uri(baseUrl);
        http.DefaultRequestHeaders.UserAgent.TryParseAdd(userAgent);
        return http;
    }
}