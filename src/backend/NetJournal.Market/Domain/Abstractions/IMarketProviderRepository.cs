using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

public interface IMarketProviderRepository
{
    Task<MarketProvider?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<MarketProvider?> GetByNameAsync(string name, CancellationToken ct = default);
    Task<IEnumerable<MarketProvider>> GetAllAsync(CancellationToken ct = default);
    Task InsertAsync(MarketProvider provider, CancellationToken ct = default);
    Task UpdateAsync(MarketProvider provider, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}