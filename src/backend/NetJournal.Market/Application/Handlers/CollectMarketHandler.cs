using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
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
        var now = DateTime.UtcNow;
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
        int instrumentsTotal = 0, quotesWritten = 0;

        // Resolve the chains up front so a mis-seeded row is reported once, not per attempt.
        var plans = new List<(MarketInstrument Instrument, List<ChainLink> Chain)>();
        foreach (var instrument in allDue)
        {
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

                    if (!await HasQuotaAsync(link.Provider, token))
                    {
                        providerErrors.Add(ErrorObject(instrument.Symbol, $"{link.Provider.Name}: quota exhausted"));
                        continue;
                    }

                    await PaceAsync(link.Provider, token);

                    // Counted BEFORE the request: a call that 404s or 429s still costs the
                    // provider its allowance, so it must not be invisible to the gate.
                    await usage.RecordCallAsync(link.Provider.Id, DateOnly.FromDateTime(DateTime.UtcNow), token);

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
                        NextAttemptAt = DateTime.UtcNow + (cooldown ?? FailureCooldown)
                    }, token);
                }
                else
                {
                    var fetchedAt = DateTime.UtcNow;
                    await instruments.UpdateAsync(instrument with
                    {
                        LastFetchedAt = fetchedAt,
                        NextAttemptAt = fetchedAt.AddHours(24) // daily fetch_frequency
                    }, token);
                }

                lock (errors)
                    errors.AddRange(providerErrors);
            });

        var status = errors.Count == 0
            ? "succeeded"
            : quotesWritten > 0 ? "partial" : (instrumentsTotal == 0 ? "succeeded" : "partial");

        await runs.CompleteAsync(
            runId, DateTime.UtcNow, status, instrumentsTotal, quotesWritten,
            JsonSerializer.Serialize(errors), ct);

        logger.LogInformation(
            "Market collect finished: {Total} instruments, {Written} quotes, status {Status}",
            instrumentsTotal, quotesWritten, status);

        return new CollectMarketResult(instrumentsTotal, quotesWritten);
    }

    private readonly record struct ChainLink(MarketProvider Provider, string Symbol);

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
    private async Task<bool> HasQuotaAsync(MarketProvider provider, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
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