using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

public interface IMarketInstrumentRepository
{
    Task<MarketInstrument?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<IEnumerable<MarketInstrument>> GetAllAsync(CancellationToken ct = default);
    Task<IEnumerable<MarketInstrument>> GetByProviderAsync(Guid providerId, CancellationToken ct = default);

    /// <summary>
    /// Instruments eligible for a collection run right now: enabled, and with no persisted
    /// cooldown (<c>next_attempt_at IS NULL OR now() &gt;= next_attempt_at</c>).
    /// </summary>
    Task<IEnumerable<MarketInstrument>> GetDueAsync(DateTime nowUtc, CancellationToken ct = default);

    Task InsertAsync(MarketInstrument instrument, CancellationToken ct = default);
    Task UpdateAsync(MarketInstrument instrument, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}