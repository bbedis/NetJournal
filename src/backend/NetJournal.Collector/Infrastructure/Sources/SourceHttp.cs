using System.Net.Http.Headers;

namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Builds a per-source <see cref="HttpClient"/>. Per-instance (not static) on purpose:
/// with a bounded parallel fan-out every source owns its own client and socket pool, so
/// one source's stall or a 429 cooldown can never leak a connection or a stuck request
/// onto another source. The honest <c>User-Agent</c> identifies the collector so a
/// friendly upstream can rate-limit it fairly instead of blocking it as a scraper.
/// </summary>
public static class SourceHttp
{
    public const int DefaultTimeoutSeconds = 30;
    public const string DefaultUserAgent = "NetJournal-Collector/1.0 (+mailto:bbedis@gmail.com)";

    public static HttpClient Create(string userAgent = DefaultUserAgent)
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds) };
        http.DefaultRequestHeaders.UserAgent.TryParseAdd(userAgent);
        return http;
    }
}
