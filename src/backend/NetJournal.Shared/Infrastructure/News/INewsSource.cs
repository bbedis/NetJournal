using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Infrastructure.News;

/// <summary>
/// An external news provider consulted only when the local corpus holds nothing that explains
/// a market move. Declared here so consuming services depend on an abstraction and never on a
/// provider's client or endpoint (rule I1); the concrete provider lives behind this interface.
/// </summary>
public interface INewsSource
{
    /// <summary>
    /// Headlines matching <paramref name="term"/>, newest first, capped at <paramref name="limit"/>.
    /// <paramref name="sinceUtc"/> narrows to items published at or after it when the provider
    /// supports a window. An empty result is normal — the caller treats it as "no sources".
    /// </summary>
    Task<IEnumerable<Article>> SearchAsync(
        string term, DateTime? sinceUtc, int limit, CancellationToken ct = default);
}