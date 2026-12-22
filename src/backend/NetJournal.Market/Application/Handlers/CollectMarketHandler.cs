using System.Collections.Concurrent;
using System.Text.Json;
using MassTransit;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared;

namespace NetJournal.Market.Application.Handlers;

/// <summary>
/// The collect pipeline (run mode `collect`, one pass then exit). Per run:
///   1. open a market_collection_run row (run_mode='collect');
///   2. resolve each due instrument's ordered fetch chain — market_instrument_source when it
///      has one, otherwise its single market_instrument.provider_id;
///   3. walk the chain position by position. A provider that is disabled, out of day/month
///      quota, or fails hands the instrument to the next position instead of losing the day;
///   4. fan out with Parallel.ForEachAsync, MaxDegreeOfParallelism =
///      command.MaxParallelFetches (decision #7) — one independent chain walk per instrument,
///      per-instrument try/catch isolation;
///   5. every HTTP attempt is counted in market_provider_usage BEFORE it is made, so a 404 or
///      429 is never invisible to the quota gate (a quote is only written on success);
///   6. 429 → persist next_attempt_at (server delay or 1h default) — never an in-run
///      Task.Delay for the wait (only pacing gaps, decision #7);
///   7. close the run row (succeeded / partial / failed).
/// </summary>
public class CollectMarketHandler(
    IMarketProviderRepository providers,
    IMarketInstrumentRepository instruments,
    IMarketInstrumentSourceRepository sources,
    IMarketQuoteRepository quotes,
    IMarketProviderUsageRepository usage,
    IMarketRunRepository runs,
    IMarketDataProviderFactory providerFactory,
    IPublishEndpoint publisher,
    ILogger<CollectMarketHandler> logger)
    : ICommandHandler<CollectMarketCommand, CollectMarketResult>
{
    // Bounded cooldown for an instrument whose whole chain failed, so a broken provider does
    // not burn the quota every run (spec §4.4).
    private static readonly TimeSpan FailureCooldown = TimeSpan.FromHours(1);

    // Fallback cooldown when a 429 carries no usable server delay.
    private static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(1);

    // Per-provider pacing state: the earliest instant the next call may go out.
    private readonly ConcurrentDictionary<Guid, DateTime> _nextAllowed = new();
    private readonly object _pacingLock = new();

    public async Task<CollectMarketResult> HandleAsync(CollectMarketCommand command, CancellationToken ct)
    {
        var now = command.NowUtc ?? DateTime.UtcNow;
        var runId = Guid.NewGuid();

        await runs.InsertAsync(new MarketRun(
            Id: runId,
            RunMode: "collect",
            StartedAt: now,
            FinishedAt: null,
            Status: "running",
            InstrumentsTotal: 0,
            QuotesWritten: 0,
            Errors: "[]"), ct);

        var providerById = (await providers.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var allDue = (await instruments.GetDueAsync(now, ct)).ToList();

        var errors = new List<JsonObject>();
        int instrumentsTotal = 0, quotesWritten = 0, skipped = 0;

        // Resolve the chains up front so a mis-seeded row is reported once, not per attempt.
        var plans = new List<(MarketInstrument Instrument, List<ChainLink> Chain)>();
        foreach (var instrument in allDue)
        {
            // Market-hours gate: fetching before the session is final (close + publish lag)
            // stores an intraday print as the day's close, and the cooldown then hides the
            // real close. Re-arm the instrument at the ready instant instead of fetching.
            if (SessionReadyUtc(instrument, now, command.EodPublishLagMinutes) is { } ready && ready > now)
            {
                await instruments.UpdateAsync(instrument with { NextAttemptAt = ready }, ct);
                skipped++;
                continue;
            }

            var chain = await ResolveChainAsync(instrument, providerById, ct);
            if (chain.Count == 0)
            {
                errors.Add(ErrorObject(instrument.Symbol, "no usable provider in chain"));
                continue;
            }

            plans.Add((instrument, chain));
        }

        instrumentsTotal = plans.Count;

        await Parallel.ForEachAsync(
            plans,
            new ParallelOptions { MaxDegreeOfParallelism = command.MaxParallelFetches, CancellationToken = ct },
            async (plan, token) =>
            {
                var (instrument, chain) = plan;
                var providerErrors = new List<JsonObject>();
                var fetched = false;
                // The longest cooldown the chain asked for, so a 429's server-supplied delay
                // survives to the instrument row instead of being flattened to the 1h default.
                TimeSpan? cooldown = null;

                foreach (var link in chain)
                {
                    token.ThrowIfCancellationRequested();

                    if (!link.Provider.Enabled)
                    {
                        providerErrors.Add(ErrorObject(instrument.Symbol, $"{link.Provider.Name}: disabled"));
                        continue;
                    }

                    if (!await HasQuotaAsync(link.Provider, now, token))
                    {
                        providerErrors.Add(ErrorObject(instrument.Symbol, $"{link.Provider.Name}: quota exhausted"));
                        continue;
                    }

                    await PaceAsync(link.Provider, token);

                    // Counted BEFORE the request: a call that 404s or 429s still costs the
                    // provider its allowance, so it must not be invisible to the gate.
                    await usage.RecordCallAsync(link.Provider.Id, DateOnly.FromDateTime(now), token);

                    try
                    {
                        var data = providerFactory.Create(link.Provider.Name);
                        var quote = await data.GetDailyQuoteAsync(instrument.Id, link.Symbol, token);
                        await quotes.UpsertAsync(quote, token);
                        Interlocked.Add(ref quotesWritten, 1);
                        fetched = true;
                        break;
                    }
                    catch (MarketProviderException ex) when (ex.RetryAfter is { } delay)
                    {
                        // 429: hand the instrument to the next position, never wait in-run.
                        providerErrors.Add(ErrorObject(instrument.Symbol, ex.Message));
                        cooldown = delay > TimeSpan.Zero ? delay : DefaultCooldown;
                    }
                    catch (MarketProviderException ex)
                    {
                        providerErrors.Add(ErrorObject(instrument.Symbol, ex.Message));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Per-instrument isolation: a failure here must not block another
                        // instrument or another chain position.
                        providerErrors.Add(ErrorObject(instrument.Symbol, ex.Message));
                    }
                }

                if (!fetched)
                {
                    // The whole chain failed — cool the instrument down, not one provider.
                    await instruments.UpdateAsync(instrument with
                    {
                        NextAttemptAt = now + (cooldown ?? FailureCooldown)
                    }, token);
                }
                else
                {
                    // Anchor the next attempt to the next session-ready instant, not a blind
                    // +24h: a fetch made just after today's close must not lock the
                    // instrument until tomorrow morning, when the real close is out.
                    var nextReady = SessionReadyUtc(instrument, now, command.EodPublishLagMinutes);
                    await instruments.UpdateAsync(instrument with
                    {
                        LastFetchedAt = now,
                        NextAttemptAt = nextReady is null
                            ? now.AddHours(24) // ungated: legacy daily cadence
                            : nextReady.Value <= now ? nextReady.Value.AddDays(1) : nextReady.Value
                    }, token);
                }

                lock (errors)
                    errors.AddRange(providerErrors);
            });

        // A run that attempted instruments and wrote no quote at all failed outright — it is
        // not "partial", which means some of it landed. Nothing due is a success, not a failure.
        var status = (Errors: errors.Count, Written: quotesWritten, Total: instrumentsTotal) switch
        {
            (0, _, _) => "succeeded",
            (_, > 0, _) => "partial",
            (_, 0, 0) => "succeeded",
            _ => "failed"
        };

        await runs.CompleteAsync(
            runId, now, status, instrumentsTotal, quotesWritten,
            JsonSerializer.Serialize(errors), ct);

        logger.LogInformation(
            "Market collect finished: {Total} instruments, {Written} quotes, {Skipped} skipped (session not final), status {Status}",
            instrumentsTotal, quotesWritten, skipped, status);

        // The run is closed, so open consoles can be told the quotes moved.
        await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Collect, ct);

        return new CollectMarketResult(instrumentsTotal, quotesWritten);
    }

    private readonly record struct ChainLink(MarketProvider Provider, string Symbol);

    // The instant today's session becomes final for this instrument: exchange close + publish
    // lag, in the instrument's own timezone, expressed in UTC. Null = ungated (no market
    // hours on the row, or an unresolvable zone — collection must not be blocked by a bad
    // seed value, so an unknown zone degrades to the legacy cadence rather than guessing).
    // Exchange close times come from the seed, not from a provider API — they are general
    // knowledge and have not been re-verified per exchange.
    private static DateTime? SessionReadyUtc(MarketInstrument instrument, DateTime utcNow, int lagMinutes)
    {
        if (instrument.MarketTz is not { Length: > 0 } tzId || instrument.MarketClose is not { } close)
            return null;

        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(tzId);
            var local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, tz);
            var readyLocal = local.Date + close.ToTimeSpan() + TimeSpan.FromMinutes(lagMinutes);
            return TimeZoneInfo.ConvertTimeToUtc(readyLocal, tz);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }

    // The chain is market_instrument_source when present, else the instrument's own provider.
    // A position whose provider row is missing is dropped rather than guessed at.
    private async Task<List<ChainLink>> ResolveChainAsync(
        MarketInstrument instrument,
        Dictionary<Guid, MarketProvider> providerById,
        CancellationToken ct)
    {
        var rows = (await sources.GetByInstrumentAsync(instrument.Id, ct)).ToList();

        if (rows.Count == 0)
        {
            return providerById.TryGetValue(instrument.ProviderId, out var single)
                ? [new ChainLink(single, instrument.Symbol)]
                : [];
        }

        var chain = new List<ChainLink>();
        foreach (var row in rows)
        {
            if (providerById.TryGetValue(row.ProviderId, out var provider))
                chain.Add(new ChainLink(provider, row.ProviderSymbol));
        }

        return chain;
    }

    // Day and month gates over market_provider_usage, in GMT (decision #6).
    private async Task<bool> HasQuotaAsync(MarketProvider provider, DateTime nowUtc, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(nowUtc);
        var gmtStartOfMonth = new DateOnly(today.Year, today.Month, 1);

        if (provider.RatePerDay is { } perDay)
        {
            var usedDay = await usage.CountCallsAsync(provider.Id, today, today, ct);
            if (usedDay >= perDay)
                return false;
        }

        if (provider.RatePerMonth is { } perMonth)
        {
            var usedMonth = await usage.CountCallsAsync(provider.Id, gmtStartOfMonth, today, ct);
            if (usedMonth >= perMonth)
                return false;
        }

        return true;
    }

    // Per-minute pacing inside a chain walk (decision #7): min gap = 60/rate_per_min seconds.
    // Pacing, not a cooldown wait. Approximate under parallel fan-out by design — the bound is
    // MaxParallelFetches, and a provider that still 429s is handled by the chain, not here.
    private async Task PaceAsync(MarketProvider provider, CancellationToken ct)
    {
        var ratePerMin = provider.RatePerMin;
        if (ratePerMin is null or <= 0)
            return;

        var gap = TimeSpan.FromSeconds(60d / ratePerMin.Value);
        var now = DateTime.UtcNow;
        DateTime ready;

        lock (_pacingLock)
        {
            var earliest = _nextAllowed.TryGetValue(provider.Id, out var last) ? last : now;
            ready = earliest > now ? earliest : now;
            _nextAllowed[provider.Id] = ready + gap;
        }

        if (ready > now)
            await Task.Delay(ready - now, ct);
    }

    private static JsonObject ErrorObject(string symbol, string message)
        => new JsonObject { ["symbol"] = symbol, ["error"] = message };
}