using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

/// <summary>
/// Reads an instrument's ordered fetch chain. The collect handler walks it position by position
/// so one provider's outage, 429 or exhausted quota degrades to the next source instead of
/// losing the day's quote for that instrument.
/// </summary>
public interface IMarketInstrumentSourceRepository
{
    /// <summary>
    /// The chain for one instrument, ordered by <c>position</c>. Empty when the instrument has
    /// no chain — the caller then falls back to its single <c>provider_id</c>.
    /// </summary>
    Task<IEnumerable<MarketInstrumentSource>> GetByInstrumentAsync(Guid instrumentId, CancellationToken ct = default);
}