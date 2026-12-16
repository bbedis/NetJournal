using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

public interface IMarketRunRepository
{
    Task InsertAsync(MarketRun run, CancellationToken ct = default);

    /// <summary>Close the run row: status, finished_at, counts, and the errors JSONB array.</summary>
    Task CompleteAsync(Guid id, DateTime finishedAtUtc, string status, int instrumentsTotal, int quotesWritten, string errorsJson, CancellationToken ct = default);

    Task<MarketRun?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<IEnumerable<MarketRun>> GetRecentAsync(int limit, CancellationToken ct = default);
}