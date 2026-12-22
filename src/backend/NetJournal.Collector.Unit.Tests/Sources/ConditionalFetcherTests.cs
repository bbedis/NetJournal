using System.Diagnostics;
using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Unit.Tests.Infrastructure;
using NetJournal.Shared.Domain.ValueObjects;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;
using Polly;
using Polly.Retry;

namespace NetJournal.Collector.Unit.Tests.Sources;

// T2.1 — the conditional GET + per-source cooldown seam. A fast pipeline (MaxRetryAttempts=1,
// 1 ms) is injected so 5xx / 429-fallback retries don't wait the real exponential backoff.
public class ConditionalFetcherTests
{
    private static ResiliencePipeline ShortPipeline()
    {
        var builder = new ResiliencePipelineBuilder();
        builder.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 1,
            Delay = TimeSpan.FromMilliseconds(1),
            BackoffType = DelayBackoffType.Constant,
            ShouldHandle = new PredicateBuilder()
                .Handle<HttpRequestException>()
                .Handle<RetryableHttpException>()
        });
        return builder.Build();
    }

    private static ConditionalFetcher NewFetcher(FakeHttpHandler handler, ISourceCacheRepository cache,
        TimeSpan? maxRetryAfter = null, int? cadenceMinutes = null,
        Guid? providerId = null, int? ratePerDay = null,
        IMarketProviderUsageRepository? usage = null)
    {
        var http = new System.Net.Http.HttpClient(handler);
        var config = new SourceConfig("rss", "http://example.com/feed", 10,
            CadenceMinutes: cadenceMinutes, ProviderId: providerId, RatePerDay: ratePerDay);
        return new ConditionalFetcher(http, cache, config, NullLogger<ConditionalFetcher>.Instance,
            ShortPipeline(), maxRetryAfter, usage: usage);
    }

    // ── T6.1 / T6.2 — the provider's daily allowance ─────────────────────────────────

    [Fact]
    public async Task FetchAsync_404_WithQuota_ShouldStillHaveRecordedTheAttempt()
    {
        // A call that returns nothing still costs the provider its allowance — EODHD's own docs
        // state 404s are billed. Recording after the response would hide every failed call, and a
        // run that failed every instrument would look like a free day. Reaching the record at all
        // proves it happened BEFORE the request: the 404 throws out of the pipeline.
        var cache = Substitute.For<ISourceCacheRepository>();
        var usage = Substitute.For<IMarketProviderUsageRepository>();
        var providerId = Guid.NewGuid();
        var handler = new FakeHttpHandler(FakeHttpHandler.Status(HttpStatusCode.NotFound));

        Func<Task> act = () => NewFetcher(handler, cache,
            providerId: providerId, ratePerDay: 25, usage: usage).FetchAsync();

        await act.Should().ThrowAsync<HttpStatusException>();
        handler.Requests.Should().ContainSingle();
        await usage.Received(1).RecordCallAsync(providerId, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FetchAsync_ProviderWithoutADailyCap_ShouldStillRecordTheAttempt()
    {
        // newsdata and finnhub are seeded with rate_per_day = NULL — no published daily cap — so
        // they have a cadence but no allowance. The COUNT must still happen: Market splits it the
        // same way (HasQuotaAsync checks a cap if one exists, then RecordCallAsync runs whatever
        // the caps are). Counting only capped providers would mean a cap added later starts from
        // zero with no history for the day, defeating "a lowered limit takes effect without a
        // deploy". Found by reading the live usage table after a real cycle: neither provider had
        // a row while marketaux and guardian did.
        var cache = Substitute.For<ISourceCacheRepository>();
        var usage = Substitute.For<IMarketProviderUsageRepository>();
        var providerId = Guid.NewGuid();
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>"));

        var result = await NewFetcher(handler, cache,
            providerId: providerId, ratePerDay: null, usage: usage).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Content);
        // Recorded, but never counted against an allowance that does not exist.
        await usage.Received(1).RecordCallAsync(providerId, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        await usage.DidNotReceiveWithAnyArgs()
            .CountCallsAsync(default, default, default, default);
    }

    [Fact]
    public async Task FetchAsync_DailyAllowanceSpent_ShouldSkipSource_WithNoHttp()
    {
        // The counter closes the gate: no download, no annotation, and the source is anchored to
        // the next GMT midnight rather than "soon", because the allowance resets with the
        // provider's own day.
        var cache = Substitute.For<ISourceCacheRepository>();
        var usage = Substitute.For<IMarketProviderUsageRepository>();
        var providerId = Guid.NewGuid();
        // A 200 is enqueued: if the gate failed open, this would be downloaded.
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>"));
        usage.CountCallsAsync(providerId, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(25);

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var result = await NewFetcher(handler, cache,
            providerId: providerId, ratePerDay: 25, usage: usage).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.CooldownActive);
        handler.Requests.Should().BeEmpty("the allowance was already spent");
        upserted!.NextAttemptAtUtc!.Value.Date.Should().Be(DateTime.UtcNow.Date.AddDays(1));
        // Nothing was spent this cycle, so nothing is recorded against it.
        await usage.DidNotReceive().RecordCallAsync(Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FetchAsync_WithoutAProvider_ShouldNotTouchTheCounter()
    {
        // Every RSS feed has no provider, so the gate must stay out of its way entirely — no count,
        // no record, no extra query.
        var cache = Substitute.For<ISourceCacheRepository>();
        var usage = Substitute.For<IMarketProviderUsageRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>"));

        var result = await NewFetcher(handler, cache, usage: usage).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Content);
        await usage.DidNotReceiveWithAnyArgs()
            .CountCallsAsync(default, default, default, default);
        await usage.DidNotReceiveWithAnyArgs()
            .RecordCallAsync(default, default, default);
    }

    // ── 200: parse + refresh validators, clear cooldown ────────────────────────────────

    [Fact]
    public async Task FetchAsync_200WithValidators_ShouldReturnContent_AndRefreshCache_ClearingCooldown()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var lastModified = DateTimeOffset.UtcNow.AddMinutes(-5).UtcDateTime;
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>", etag: "\"v1\"", lastModified: lastModified));

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var result = await NewFetcher(handler, cache).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Content);
        result.Content.Should().NotBeNull();
        // New validators stored, cooldown cleared (NextAttemptAtUtc = null).
        upserted.Should().NotBeNull();
        upserted!.NextAttemptAtUtc.Should().BeNull();
        upserted.ETag.Should().Contain("v1");
    }

    [Fact]
    public async Task FetchAsync_200_When_CacheUpsertThrows_ShouldStillReturnContent()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Throws(new Exception("db blip"));
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>"));

        var result = await NewFetcher(handler, cache).FetchAsync();

        // Best-effort upsert: a cache write failure must never drop a freshly downloaded body.
        result.Kind.Should().Be(FetchResultKind.Content);
        result.Content.Should().NotBeNull();
    }

    // A scheduled source anchors instead of clearing: clearing would hand the quota back to the
    // global interval, which is exactly what shortening that interval must not do.
    [Fact]
    public async Task FetchAsync_WithCadence_ShouldAnchorNextAttempt_InsteadOfClearingIt()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>", etag: "\"v2\""));

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var result = await NewFetcher(handler, cache, cadenceMinutes: 120).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Content);
        upserted!.NextAttemptAtUtc.Should()
            .BeCloseTo(DateTime.UtcNow.AddMinutes(120), TimeSpan.FromSeconds(5));
        upserted.ETag.Should().Contain("v2"); // the validators are refreshed exactly as unscheduled
    }

    // ── 304: unchanged, no download, no upsert, conditional headers sent ─────────────────

    [Fact]
    public async Task FetchAsync_304_ShouldReturnUnchanged_SendConditionalHeaders_AndNotUpsert()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var entry = new SourceCacheEntry(
            "http://example.com/feed", ETag: "\"v1\"", LastModified: DateTimeOffset.UtcNow.AddMinutes(-10).UtcDateTime, NextAttemptAtUtc: null);
        cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SourceCacheEntry?>(entry));
        var handler = new FakeHttpHandler(FakeHttpHandler.NotModified());

        var result = await NewFetcher(handler, cache).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Unchanged);
        result.Content.Should().BeNull();
        await cache.DidNotReceive().UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>());

        var request = handler.Requests.Single();
        request.Headers.IfNoneMatch.Should().NotBeEmpty();
        request.Headers.TryGetValues("If-None-Match", out var inm);
        inm.Should().Contain(v => v.Contains("v1"));
        request.Headers.IfModifiedSince.Should().NotBeNull();
    }

    [Fact]
    public async Task FetchAsync_304_WithOnlyEtag_ShouldSendIfNoneMatch_Only()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var entry = new SourceCacheEntry(
            "http://example.com/feed", ETag: "\"v1\"", LastModified: null, NextAttemptAtUtc: null);
        cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SourceCacheEntry?>(entry));
        var handler = new FakeHttpHandler(FakeHttpHandler.NotModified());

        var result = await NewFetcher(handler, cache).FetchAsync();

        var request = handler.Requests.Single();
        request.Headers.IfNoneMatch.Should().NotBeEmpty();
        request.Headers.TryGetValues("If-None-Match", out var inm);
        inm.Should().Contain(v => v.Contains("v1"));
        request.Headers.IfModifiedSince.Should().BeNull();
    }

    // The trap. An unscheduled 304 leaves next_attempt_at untouched (the test above). A SCHEDULED
    // one must re-anchor, or the anchor stays in the past, the source stays eligible, and the
    // cadence is defeated by the first unchanged feed it meets — which on a second poll is most.
    [Fact]
    public async Task FetchAsync_304_WithCadence_ShouldReAnchor_PreservingValidators()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var prior = new SourceCacheEntry(
            "http://example.com/feed", ETag: "\"v1\"",
            LastModified: DateTimeOffset.UtcNow.AddMinutes(-10).UtcDateTime, NextAttemptAtUtc: null);
        cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SourceCacheEntry?>(prior));
        var handler = new FakeHttpHandler(FakeHttpHandler.NotModified());

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var result = await NewFetcher(handler, cache, cadenceMinutes: 120).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Unchanged);
        upserted.Should().NotBeNull();
        upserted!.NextAttemptAtUtc.Should()
            .BeCloseTo(DateTime.UtcNow.AddMinutes(120), TimeSpan.FromSeconds(5));
        upserted.ETag.Should().Be("\"v1\"");
        upserted.LastModified.Should().Be(prior.LastModified);
    }

    // ── 429: per-source cooldown, no delay in the pipeline ────────────────────────────────

    [Fact]
    public async Task FetchAsync_429WithRetryAfter_ShouldSetCooldown_PreservingValidators_WithoutDelaying()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var prior = new SourceCacheEntry(
            "http://example.com/feed", ETag: "\"v1\"", LastModified: DateTimeOffset.UtcNow.AddMinutes(-30).UtcDateTime, NextAttemptAtUtc: null);
        cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SourceCacheEntry?>(prior));
        var handler = new FakeHttpHandler(FakeHttpHandler.RateLimited(retryAfter: "120"));

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var sw = Stopwatch.StartNew();
        var result = await NewFetcher(handler, cache).FetchAsync();
        sw.Stop();

        result.Kind.Should().Be(FetchResultKind.CooldownSet);
        result.Content.Should().BeNull();
        // No Task.Delay in the 429 path — the cooldown is persisted, the cycle is never stalled.
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));

        // Cooldown set, prior validators preserved.
        upserted.Should().NotBeNull();
        upserted!.NextAttemptAtUtc.Should().NotBeNull();
        var expectedDue = DateTime.UtcNow.AddSeconds(120);
        upserted.NextAttemptAtUtc!.Value.Should().BeCloseTo(expectedDue, TimeSpan.FromSeconds(5));
        upserted.ETag.Should().Be("\"v1\"");
        upserted.LastModified.Should().Be(prior.LastModified);
    }

    [Theory]
    [InlineData(null)]      // absent
    [InlineData("garbage")] // present but unparseable
    public async Task FetchAsync_429WithoutUsableRetryAfter_ShouldThrowRetryable_AndNotPersist(string? retryAfter)
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = FakeHttpHandler.Looping(FakeHttpHandler.RateLimited(retryAfter));

        var act = () => NewFetcher(handler, cache).FetchAsync();

        // Unparseable/absent => fall back to the pipeline's exponential backoff, not a parked source.
        await act.Should().ThrowAsync<RetryableHttpException>();
        await cache.DidNotReceive().UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FetchAsync_429WithHugeRetryAfter_ShouldCapAtPollingInterval()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.RateLimited(retryAfter: "999999")); // ~11.5 days

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var result = await NewFetcher(handler, cache, maxRetryAfter: TimeSpan.FromMinutes(10)).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.CooldownSet);
        upserted.Should().NotBeNull();
        var expectedDue = DateTime.UtcNow.AddMinutes(10);
        upserted!.NextAttemptAtUtc!.Value.Should().BeCloseTo(expectedDue, TimeSpan.FromMinutes(1));
    }

    // Neither value may shorten the other: a short Retry-After must not pull the schedule forward,
    // and a long cooldown must not be clipped by the cadence.
    [Theory]
    // (Retry-After, cadence minutes, the later of the two in minutes)
    [InlineData("60", 120, 120)]
    [InlineData("14400", 60, 240)]
    public async Task FetchAsync_429_WithCadence_ShouldPersistTheLaterOfTheTwo(
        string retryAfter, int cadenceMinutes, int expectedMinutes)
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.RateLimited(retryAfter));

        SourceCacheEntry? upserted = null;
        cache.When(x => x.UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>()))
            .Do(x => upserted = x.Arg<SourceCacheEntry>());

        var result = await NewFetcher(handler, cache, cadenceMinutes: cadenceMinutes).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.CooldownSet);
        upserted!.NextAttemptAtUtc!.Value.Should()
            .BeCloseTo(DateTime.UtcNow.AddMinutes(expectedMinutes), TimeSpan.FromSeconds(5));
    }

    // ── 5xx: transient, still retried (regression guard vs the SendAsync switch) ─────────

    [Fact]
    public async Task FetchAsync_503_ShouldThrowRetryable_AfterExhaustingRetries()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = FakeHttpHandler.Looping(FakeHttpHandler.Status(HttpStatusCode.InternalServerError));

        var act = () => NewFetcher(handler, cache).FetchAsync();

        await act.Should().ThrowAsync<RetryableHttpException>();
        handler.Requests.Should().HaveCount(2); // 1 initial + 1 retry (MaxRetryAttempts = 1)
    }

    // ── 4xx (≠429): permanent, isolated after a single try ──────────────────────────────

    [Fact]
    public async Task FetchAsync_404_ShouldThrowHttpStatus_AndNotRetry()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Status(HttpStatusCode.NotFound));

        var act = () => NewFetcher(handler, cache).FetchAsync();

        await act.Should().ThrowAsync<HttpStatusException>();
        handler.Requests.Should().HaveCount(1); // HttpStatusException not in ShouldHandle => no retry
    }

    // ── cooldown gate: skip the source, no HTTP, no upsert ───────────────────────────────

    [Fact]
    public async Task FetchAsync_CooldownActive_ShouldSkipSource_WithNoHttp_AndNoUpsert()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var entry = new SourceCacheEntry(
            "http://example.com/feed", ETag: null, LastModified: null, NextAttemptAtUtc: DateTime.UtcNow.AddHours(1));
        cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<SourceCacheEntry?>(entry));
        var handler = new FakeHttpHandler(); // no responses: any HTTP would throw

        var result = await NewFetcher(handler, cache).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.CooldownActive);
        handler.Requests.Should().BeEmpty();
        await cache.DidNotReceive().UpsertAsync(Arg.Any<SourceCacheEntry>(), Arg.Any<CancellationToken>());
    }

    // ── DB resilience: a cache read blip degrades to a full re-download ──────────────────

    [Fact]
    public async Task FetchAsync_When_CacheReadThrows_ShouldDegrade_ToReDownload_WithoutValidators()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        cache.When(x => x.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()))
            .Throws(new Exception("db blip"));
        var handler = new FakeHttpHandler(FakeHttpHandler.Ok("<rss/>"));

        var result = await NewFetcher(handler, cache).FetchAsync();

        result.Kind.Should().Be(FetchResultKind.Content);
        var request = handler.Requests.Single();
        request.Headers.IfNoneMatch.Should().BeEmpty();
        request.Headers.IfModifiedSince.Should().BeNull();
    }

    // ── shared 5 MiB body guard (previously RSS-only) ────────────────────────────────────

    [Fact]
    public async Task FetchAsync_ContentOver5MiB_ShouldThrowInvalidData()
    {
        var cache = Substitute.For<ISourceCacheRepository>();
        var oversized = new byte[5 * 1024 * 1024 + 1];
        var handler = new FakeHttpHandler(FakeHttpHandler.OkBytes(oversized));

        var act = () => NewFetcher(handler, cache).FetchAsync();

        await act.Should().ThrowAsync<InvalidDataException>();
    }
}
