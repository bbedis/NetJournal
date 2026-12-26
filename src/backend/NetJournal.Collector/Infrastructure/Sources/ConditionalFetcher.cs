using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.RateLimiting;
using NetJournal.Shared.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Repositories;
using Polly;

namespace NetJournal.Collector.Infrastructure.Sources;

// The outcome of a single conditional GET. The reader switches on <see cref="FetchResultKind"/>:
// only <see cref="FetchResultKind.Content"/> carries a body to parse; the others are cheap
// no-ops (304 / cooldown) that save a download and an annotation.
public enum FetchResultKind
{
    Content,
    Unchanged,
    CooldownActive,
    CooldownSet
}

public readonly record struct FetchResult(FetchResultKind Kind, byte[]? Content);

/// <summary>
/// Shared HTTP + per-source-state seam, injected into every reader (<c>RssReader</c> /
/// <c>ApiReader</c> / <c>Scraper</c>), which differ only in how they parse the body. It owns
/// the concerns that would otherwise be triplicated across readers:
/// <list type="bullet">
/// <item>conditional GET — send the stored <c>If-None-Match</c> / <c>If-Modified-Since</c>
/// validators and short-circuit on <c>304</c> (no download, no annotation);</item>
/// <item>per-source <c>429</c> cooldown — read <c>Retry-After</c>, persist
/// <c>next_attempt_at</c> in <see cref="ISourceCacheRepository"/>, and skip the source THIS
/// cycle with <b>no delay in the pipeline</b> (a <see cref="CooldownActive"/> on the next
/// poll); a missing/unparseable <c>Retry-After</c> falls back to the pipeline's exponential
/// backoff instead of parking the source;</item>
/// <item>a <b>scheduled cadence</b> — when <c>SourceConfig.CadenceMinutes</c> is set, a success
/// anchors <c>next_attempt_at</c> to <c>now + cadence</c> instead of clearing it, so the source
/// is fetched at most that often whatever the global polling interval says. This is what keeps a
/// free-tier API key inside its daily quota; <c>null</c> (every unscheduled source) is the
/// pre-cadence behavior exactly;</item>
/// <item>a status-aware GET — <see cref="HttpClient.SendAsync"/> does not throw on a non-2xx
/// (unlike <c>GetByteArrayAsync</c> / <c>GetStringAsync</c>), so 5xx must be surfaced as a
/// retryable exception and 4xx (≠429) as a non-retryable one;</item>
/// <item>a shared 5 MiB body guard and a per-instance <see cref="HttpClient"/> carrying the
/// honest <c>User-Agent</c>.</item>
/// </list>
/// Cache writes are best-effort: a DB blip on the <c>source_cache</c> write must never drop a
/// freshly downloaded body — the cost is one redundant re-poll.
/// </summary>
public sealed class ConditionalFetcher(
    HttpClient http,
    ISourceCacheRepository cache,
    SourceConfig config,
    ILogger<ConditionalFetcher> logger,
    ResiliencePipeline? pipeline = null,
    TimeSpan? maxRetryAfter = null,
    // config.Url doubles as the source_cache key, so it must stay free of credentials. A keyed
    // provider appends its secret here instead: the request goes here, the cache key does not.
    // Defaults to config.Url, which is every existing caller's behavior.
    string? requestUrl = null,
    // The SHARED usage counter. Present only when the source has a provider with a daily allowance;
    // null means no gate, which is every unscheduled RSS feed. It is the same counter Market
    // increments, so a key both services spend is spent from one allowance.
    IMarketProviderUsageRepository? usage = null,
    // A provider that takes its credential in a HEADER rather than the query string: currentsapi
    // answers 401 Invalid token to ?apiKey= and only accepts "Authorization: Bearer <key>". Set by
    // the builder from the provider's auth strategy. Null = no header, which is every other
    // provider's behavior. Like requestUrl, it never touches config.Url (the cache key).
    string? authHeaderValue = null)
{
    // Shared by the 3 readers: a single oversize body used to guard only the RSS reader; now
    // every reader's body flows through this one guard. Exceeding it is a non-retryable
    // InvalidDataException (it would fail identically on every retry).
    private const int MaxFeedBytes = 5 * 1024 * 1024;

    private readonly TimeSpan maxRetryAfter = maxRetryAfter ?? TimeSpan.FromHours(6);
    private readonly ResiliencePipeline _pipeline = pipeline ?? RateLimiterFactory.Create(config);

    public async Task<FetchResult> FetchAsync(CancellationToken ct = default)
    {
        // 1. Read the per-source state (validators + cooldown). A DB blip here is NON-fatal:
        //    degrade to a full re-download (no validators) rather than fail the source.
        SourceCacheEntry? entry = null;
        try
        {
            entry = await cache.GetAsync(config.Url, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "source_cache read failed for {Url}; re-downloading", config.Url);
        }

        // 2. Cooldown gate: a prior 429 or a scheduled cadence stored next_attempt_at; until it
        //    elapses we send nothing and return CooldownActive (no HTTP, no upsert) — the source
        //    is simply skipped. Both are the same operation: "do not fetch before this instant".
        if (entry?.NextAttemptAtUtc is { } due && due > DateTime.UtcNow)
        {
            // A scheduled skip is not a cooldown: that source was never rate-limited.
            logger.LogInformation(config.CadenceMinutes is null
                ? "Source {Url} in cooldown until {Due}"
                : "Source {Url} scheduled; next attempt {Due}", config.Url, due);
            return new FetchResult(FetchResultKind.CooldownActive, null);
        }

        // 3. Quota gate — the provider's DAILY ALLOWANCE, from the SHARED counter. Two rules, both
        //    lessons Market already paid for: the attempt is recorded BEFORE the request (a 404 or a
        //    429 still costs its allowance, so a run that failed every call cannot look like a free
        //    day), and the gate closes once the day's count reaches the allowance.
        //
        //    The COUNT is unconditional; only the GATE needs an allowance. Market splits it the same
        //    way (CollectMarketHandler: HasQuotaAsync checks a cap if one exists, then RecordCallAsync
        //    runs whatever the caps are). Counting only capped providers would mean a cap added later
        //    — newsdata and finnhub are both NULL today — starts from zero with no history for the
        //    day, which is exactly the "a lowered limit takes effect without a deploy" property this
        //    gate exists to provide.
        if (usage is not null && config.ProviderId is { } providerId)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            try
            {
                if (config.RatePerDay is { } allowance)
                {
                    var spent = await usage.CountCallsAsync(providerId, today, today, ct);
                    if (spent >= allowance)
                    {
                        // Anchored to the next GMT midnight, not "soon": the allowance resets with the
                        // provider's own day, so a shorter anchor would only re-poll into a closed gate.
                        await TryUpsertAsync(new SourceCacheEntry(
                            config.Url,
                            ETag: entry?.ETag,
                            LastModified: entry?.LastModified,
                            NextAttemptAtUtc: DateTime.UtcNow.Date.AddDays(1)), ct);
                        logger.LogWarning("Source {Url} skipped; {Allowance}/day allowance spent ({Spent})",
                            config.Url, allowance, spent);
                        return new FetchResult(FetchResultKind.CooldownActive, null);
                    }
                }

                // Before the request, not after — see IMarketProviderUsageRepository.
                await usage.RecordCallAsync(providerId, today, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A counter blip must not drop the cycle: degrade to fetching ungated rather than
                // fail the source. The cost is one request the day's total does not show.
                logger.LogWarning(ex, "usage counter unavailable for {Url}; fetching ungated", config.Url);
            }
        }

        // 4. Conditional GET, status-aware, INSIDE the retry pipeline. A typed
        // RetryableHttpException (a 5xx, or a 429 with no usable Retry-After) is retried by the
        // exponential backoff; a permanent 4xx (HttpStatusException, not in ShouldHandle) and the
        // 304 / 429-cooldown / 2xx outcomes return or throw an unhandled type, so they are never
        // retried. A fresh request per attempt — an HttpRequestMessage may only be sent once.
        return await _pipeline.ExecuteAsync(async t =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, requestUrl ?? config.Url);
            // RFC 7232: send both validators when we have both, ETag only when only ETag is known.
            // A corrupt stored ETag is skipped rather than crash the fetch.
            if (entry?.ETag is { } etag && EntityTagHeaderValue.TryParse(etag, out var tag))
                request.Headers.IfNoneMatch.Add(tag);
            if (entry?.LastModified is { } lm)
                request.Headers.IfModifiedSince =
                    DateTimeOffset.FromUnixTimeSeconds(new DateTimeOffset(lm).ToUnixTimeSeconds());
            // Set on the request only — it is a credential, so it is deliberately NOT logged and
            // NOT part of config.Url, which is the source_cache key persisted to Postgres.
            if (authHeaderValue is not null)
                request.Headers.TryAddWithoutValidation("Authorization", authHeaderValue);

            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, t);
            switch (response.StatusCode)
            {
                case HttpStatusCode.NotModified: // 304 — unchanged: no download, no upsert.
                    logger.LogInformation("Source {Url} unchanged (304)", config.Url);
                    // An unscheduled 304 leaves next_attempt_at alone — that is the existing
                    // contract. A SCHEDULED one must re-anchor: leaving the stale (past) anchor in
                    // place keeps the source eligible, so the cadence would be defeated by the
                    // first unchanged feed it met, which on a second poll is most of them.
                    if (config.CadenceMinutes is not null)
                        await TryUpsertAsync(new SourceCacheEntry(
                            config.Url,
                            ETag: entry?.ETag,
                            LastModified: entry?.LastModified,
                            NextAttemptAtUtc: AnchorFrom(DateTime.UtcNow)), ct);
                    return new FetchResult(FetchResultKind.Unchanged, null);

                case HttpStatusCode.TooManyRequests: // 429 — persist a cooldown, skip this cycle.
                    return await HandleRateLimitAsync(response, entry, t);

                default:
                    var code = (int)response.StatusCode;
                    if (code >= 500)
                        // 5xx is transient: surface as retryable so the pipeline's exponential
                        // backoff still fires (regression guard — SendAsync no longer throws for it).
                        throw new RetryableHttpException($"Source {config.Url} returned {code}");

                    if (code >= 400)
                        // 4xx (≠429) is a permanent client error: isolate the source, do not retry.
                        throw new HttpStatusException(code, $"Source {config.Url} returned {code}");

                    return await HandleContentAsync(response, t);
            }
        }, ct);
    }

    private async Task<FetchResult> HandleContentAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > MaxFeedBytes)
            throw new InvalidDataException($"Feed for {config.Url} exceeds the {MaxFeedBytes} byte limit.");

        // 2xx: refresh the validators we just saw, then anchor the next attempt (scheduled sources)
        // or clear it (unscheduled). Best-effort — a cache write failure must never drop the body
        // we just downloaded.
        var refreshed = new SourceCacheEntry(
            config.Url,
            // Store the raw ETag (canonical, quoted form) so it round-trips on re-send; the
            // ETag-only validator is otherwise the only one some feeds use.
            ETag: response.Headers.ETag?.ToString(),
            LastModified: TryParseLastModified(response),
            NextAttemptAtUtc: AnchorFrom(DateTime.UtcNow));
        await TryUpsertAsync(refreshed, ct);

        return new FetchResult(FetchResultKind.Content, bytes);
    }

    // The instant this source may next be fetched: now + its cadence when it has one, null when it
    // does not. Null is what keeps every unscheduled source on the global polling cycle.
    private DateTime? AnchorFrom(DateTime from)
        => config.CadenceMinutes is { } minutes ? from.AddMinutes(minutes) : null;

    private async Task<FetchResult> HandleRateLimitAsync(HttpResponseMessage response, SourceCacheEntry? entry, CancellationToken ct)
    {
        // Retry-After is either a delta-seconds or an HTTP-date. Absent/unparseable => fall back
        // to the pipeline's exponential backoff (do NOT persist a cooldown we cannot bound —
        // preserves the pre-send behavior). Parseable-but-huge => cap at the poll interval so a
        // malformed header can never park the source for weeks.
        var retryAfter = response.Headers.RetryAfter;
        var now = DateTimeOffset.UtcNow;
        TimeSpan? delay = retryAfter?.Delta
            ?? (retryAfter?.Date is { } date ? (date > now ? date - now : TimeSpan.Zero) : null);

        if (delay is not { } d)
            throw new RetryableHttpException($"Source {config.Url} 429 without a usable Retry-After");

        if (d > maxRetryAfter)
            d = maxRetryAfter;

        var due = DateTime.UtcNow.Add(d);
        // Neither value may shorten the other: the cadence is our schedule, Retry-After is the
        // provider's own opinion, and the later of the two is the only safe answer.
        // (A comparison, not Math.Max — System.Math has no DateTime overload.)
        if (config.CadenceMinutes is { } cadence)
        {
            var anchored = DateTime.UtcNow.AddMinutes(cadence);
            if (anchored > due)
                due = anchored;
        }
        // Preserve the validators we already have; only the cooldown changes.
        var cooldown = new SourceCacheEntry(
            config.Url,
            ETag: entry?.ETag,
            LastModified: entry?.LastModified,
            NextAttemptAtUtc: due);
        await TryUpsertAsync(cooldown, ct);

        logger.LogWarning("Source {Url} rate-limited (429); cooldown until {Due}", config.Url, due);
        return new FetchResult(FetchResultKind.CooldownSet, null);
    }

    // Last-Modified is not a typed property on HttpResponseHeaders in .NET, so read it from the
    // raw header values and parse defensively: a malformed value degrades to "no Last-Modified
    // stored" (the ETag validator still applies) rather than crash the fetch. HTTP-dates carry a
    // GMT/UTC suffix, so an invariant-culture parse with universal adjustment is sufficient.
    private static DateTime? TryParseLastModified(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Last-Modified", out var values))
            return null;
        foreach (var v in values)
        {
            if (DateTimeOffset.TryParse(v, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsed))
                return parsed.UtcDateTime;
        }
        return null;
    }

    private async Task TryUpsertAsync(SourceCacheEntry entry, CancellationToken ct)
    {
        try
        {
            await cache.UpsertAsync(entry, ct);
        }
        catch (Exception ex)
        {
            // A source_cache write failure is swallowed: the body / cooldown we just computed is
            // not lost to a transient DB blip (the next cycle re-polls and re-persists).
            logger.LogWarning(ex, "source_cache upsert failed for {Url}; continuing", config.Url);
        }
    }
}
