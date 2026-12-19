using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

public interface IMarketArticleRepository
{
    /// <summary>Insert; UNIQUE(topic_key, language) rejects a duplicate language for a topic.</summary>
    Task InsertAsync(MarketArticle article, CancellationToken ct = default);

    Task<MarketArticle?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<IEnumerable<MarketArticle>> GetByTopicAsync(string topicKey, CancellationToken ct = default);
    Task<IEnumerable<MarketArticle>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Admin review action: draft → published / rejected (sets published_at when publishing).</summary>
    Task SetStatusAsync(Guid id, string status, DateTime? publishedAtUtc, CancellationToken ct = default);

    /// <summary>Admin edit of a draft: rewrites title + body only, leaving provenance untouched.</summary>
    Task SetContentAsync(Guid id, string title, string body, CancellationToken ct = default);

    /// <summary>
    /// Marks a row as being rewritten (or, with <c>null</c>, as finished). The marker lives on
    /// the row so the console can show a spinner that survives a reload — nothing is held in
    /// memory between requests.
    /// </summary>
    Task SetRegeneratingAsync(Guid id, DateTime? startedAtUtc, CancellationToken ct = default);

    /// <summary>
    /// Completes an async rewrite: new title, body and provenance (model, instruments, news
    /// refs) together, plus a fresh generated_at, and clears the in-flight marker.
    /// </summary>
    Task SetRegeneratedAsync(
        Guid id, string title, string body, string model,
        string instruments, string newsRefs, CancellationToken ct = default);
}