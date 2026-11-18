using NetJournal.Shared.Domain.ValueObjects;

namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// Persists per-source collection state (<see cref="SourceCacheEntry"/>) in the
/// <c>source_cache</c> table. Shared across collector replicas: a stored cooldown applies
/// cluster-wide, and a stored validator makes every replica send the conditional headers.
/// The upsert is idempotent (<c>ON CONFLICT DO UPDATE</c>) so concurrent cycles and replicas
/// can write the same row in parallel.
/// </summary>
public interface ISourceCacheRepository
{
    /// <returns>The stored state for <paramref name="sourceUrl"/>, or <c>null</c> if the source was never seen.</returns>
    Task<SourceCacheEntry?> GetAsync(string sourceUrl, CancellationToken ct = default);

    /// <summary>Insert-or-update the row for <paramref name="entry"/>'s source URL (idempotent).</summary>
    Task UpsertAsync(SourceCacheEntry entry, CancellationToken ct = default);
}
