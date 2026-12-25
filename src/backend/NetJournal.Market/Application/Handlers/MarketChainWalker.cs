using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Market.Application.Handlers;

/// <summary>
/// The parts of a run that must not drift between the collect and backfill handlers: the
/// ordered fetch chain, the day/month quota gate over market_provider_usage, per-provider
/// pacing, and the error-object shape. One instance per run — the pacing state is per-run by
/// design. Extracted when the backfill runmode arrived so the quota gate has a single source
/// of truth (a free key is the scarce resource; two copies of its gate would eventually
/// disagree).
/// </summary>
public sealed class MarketChainWalker(
    IMarketInstrumentSourceRepository sources,
    IMarketProviderUsageRepository usage)
{
    public readonly record struct ChainLink(MarketProvider Provider, string Symbol);

    // Per-provider pacing state: the earliest instant the next call may go out.
    private readonly ConcurrentDictionary<Guid, DateTime> _nextAllowed = new();
    private readonly object _pacingLock = new();

    // The chain is market_instrument_source when present, else the instrument's own provider.
    // A position whose provider row is missing is dropped rather than guessed at.
    public async Task<List<ChainLink>> ResolveChainAsync(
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
    public async Task<bool> HasQuotaAsync(MarketProvider provider, DateTime nowUtc, CancellationToken ct)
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
    public async Task PaceAsync(MarketProvider provider, CancellationToken ct)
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

    public static JsonObject ErrorObject(string symbol, string message)
        => new() { ["symbol"] = symbol, ["error"] = message };
}