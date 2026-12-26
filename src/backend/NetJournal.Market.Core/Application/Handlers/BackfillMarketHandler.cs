using System.Text.Json;
using System.Text.Json.Nodes;
using MassTransit;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Market.Application.Handlers;

/// <summary>
/// The backfill pipeline (run mode `backfill`, one pass then exit): load historical daily bars
/// into market_quotes so the Markets page can offer ranges deeper than "since collection
/// started". Per instrument it walks the same ordered fetch chain as collect — through
/// <see cref="MarketChainWalker"/>, so the quota gate cannot drift — and asks EVERY position that
/// supports history, merging the bars into one set per instrument before writing. Merging (not
/// "first position wins") is what reaches a multi-year window: the shallow solid source at
/// position 0 (e.g. EODHD, 1 year) and the deep source further down (Tiingo/FMP, 10+ years) both
/// contribute, unioned by date. On a date conflict a solid source always beats Yahoo, the
/// registry's only unofficial provider; Yahoo fills only the dates nobody solid covers.
/// Deliberate differences from collect:
///   - no session-ready gate: history is wanted regardless of whether today's session is final;
///   - no instrument-row mutation: a backfill must not move NextAttemptAt/LastFetchedAt, which
///     are the collect schedule's state;
///   - the merged set is upserted once per instrument (IMarketQuoteRepository.UpsertAsync makes a
///     re-run idempotent), and every HTTP attempt is counted BEFORE it is made, exactly as in
///     collect — a free key is the scarce resource here too.
/// A provider whose wrapper does not implement GetHistoryAsync throws NotSupportedException;
/// that moves the instrument to the next chain position instead of failing the run.
/// </summary>
public class BackfillMarketHandler(
    IMarketProviderRepository providers,
    IMarketInstrumentRepository instruments,
    IMarketInstrumentSourceRepository sources,
    IMarketQuoteRepository quotes,
    IMarketProviderUsageRepository usage,
    IMarketRunRepository runs,
    IMarketDataProviderFactory providerFactory,
    IPublishEndpoint publisher,
    ILogger<BackfillMarketHandler> logger)
    : ICommandHandler<BackfillMarketCommand, BackfillMarketResult>
{
    public async Task<BackfillMarketResult> HandleAsync(BackfillMarketCommand command, CancellationToken ct)
    {
        var now = command.NowUtc ?? DateTime.UtcNow;
        var to = DateOnly.FromDateTime(now);
        // Clamp: an inverted or same-day window would ask every provider for nothing.
        var from = command.From < to ? command.From : to.AddDays(-1);

        var runId = Guid.NewGuid();
        await runs.InsertAsync(new MarketRun(
            Id: runId,
            RunMode: "backfill",
            StartedAt: now,
            FinishedAt: null,
            Status: "running",
            InstrumentsTotal: 0,
            QuotesWritten: 0,
            Errors: "[]"), ct);

        var providerById = (await providers.GetAllAsync(ct)).ToDictionary(p => p.Id);
        var enabled = (await instruments.GetAllAsync(ct)).Where(i => i.Enabled).ToList();
        var walker = new MarketChainWalker(sources, usage);

        var errors = new List<JsonObject>();
        int quotesWritten = 0;

        var plans = new List<(MarketInstrument Instrument, List<MarketChainWalker.ChainLink> Chain)>();
        foreach (var instrument in enabled)
        {
            var chain = await walker.ResolveChainAsync(instrument, providerById, ct);
            if (chain.Count == 0)
            {
                errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, "no usable provider in chain"));
                continue;
            }

            plans.Add((instrument, chain));
        }

        await Parallel.ForEachAsync(
            plans,
            new ParallelOptions { MaxDegreeOfParallelism = command.MaxParallelFetches, CancellationToken = ct },
            async (plan, token) =>
            {
                var (instrument, chain) = plan;
                var merged = new Dictionary<DateOnly, MarketQuote>();

                foreach (var link in chain)
                {
                    token.ThrowIfCancellationRequested();

                    if (!link.Provider.Enabled)
                    {
                        errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, $"{link.Provider.Name}: disabled"));
                        continue;
                    }

                    if (!await walker.HasQuotaAsync(link.Provider, now, token))
                    {
                        errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, $"{link.Provider.Name}: quota exhausted"));
                        continue;
                    }

                    await walker.PaceAsync(link.Provider, token);

                    // Counted BEFORE the request, as in collect: a call that 404s or 429s still
                    // costs the provider its allowance.
                    await usage.RecordCallAsync(link.Provider.Id, DateOnly.FromDateTime(now), token);

                    try
                    {
                        var data = providerFactory.Create(link.Provider.Name);
                        var bars = (await data.GetHistoryAsync(instrument.Id, link.Symbol, from, to, token)).ToList();

                        foreach (var bar in bars)
                        {
                            // Union by date. A solid source replaces an unofficial incumbent;
                            // among solids the position already stored (earlier in the chain) stays.
                            if (merged.TryGetValue(bar.QuoteDate, out var incumbent))
                            {
                                if (IsUnofficial(incumbent.Provider) && !IsUnofficial(bar.Provider))
                                    merged[bar.QuoteDate] = bar;
                            }
                            else
                            {
                                merged[bar.QuoteDate] = bar;
                            }
                        }
                        // No early return: keep walking the chain so deeper sources fill the gaps.
                    }
                    catch (NotSupportedException ex)
                    {
                        // The wrapper does not implement history: try the next position.
                        errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, ex.Message));
                    }
                    catch (MarketProviderException ex)
                    {
                        errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, ex.Message));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Per-instrument isolation: one bad symbol must not stop the others.
                        errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, ex.Message));
                    }
                }

                if (merged.Count == 0)
                {
                    errors.Add(MarketChainWalker.ErrorObject(instrument.Symbol, "no provider in chain returned history"));
                }
                else
                {
                    foreach (var bar in merged.Values)
                        await quotes.UpsertAsync(bar, token);
                    System.Threading.Interlocked.Add(ref quotesWritten, merged.Count);
                }
            });

        var status = (Errors: errors.Count, Written: quotesWritten, Total: plans.Count) switch
        {
            (0, _, _) => "succeeded",
            (_, > 0, _) => "partial",
            (_, 0, 0) => "succeeded",
            _ => "failed"
        };

        await runs.CompleteAsync(
            runId, now, status, plans.Count, quotesWritten,
            JsonSerializer.Serialize(errors), ct);

        logger.LogInformation(
            "Market backfill finished: {Total} instruments, {Written} quotes written, window {From}..{To}, status {Status}",
            plans.Count, quotesWritten, from, to, status);

        await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Backfill, ct);

        return new BackfillMarketResult(plans.Count, quotesWritten);
    }

    // Yahoo is the registry's only unofficial provider (no SLA, no published quota — see the
    // seed header). On a merge date conflict a solid source always wins over it.
    private static bool IsUnofficial(string providerName) =>
        string.Equals(providerName, "yahoo", StringComparison.OrdinalIgnoreCase);
}