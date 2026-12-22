using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// The Collector's source registry. Read-only for now: the rows are seeded, and an admin console
/// to edit them is a separate decision that has not been made. Widening this interface is cheap;
/// inventing CRUD nobody calls is not.
/// </summary>
public interface ICollectorSourceRepository
{
    /// <summary>
    /// Every enabled source, for one collection cycle. Read per cycle rather than cached, so a
    /// source disabled in the registry stops being fetched without a restart.
    /// </summary>
    Task<IEnumerable<CollectorSource>> GetEnabledAsync(CancellationToken ct = default);
}