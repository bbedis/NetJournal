using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Domain.Abstractions;

public interface IMarketArticleRepository
{
    /// <summary>Insert; UNIQUE(topic_key, language) rejects a duplicate language for a topic.</summary>
    Task InsertAsync(MarketArticle article, CancellationToken ct = default);

    Task<MarketArticle?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<IEnumerable<MarketArticle>> GetByTopicAsync(string topicKey, CancellationToken ct = default);
    Task<IEnumerable<MarketArticle>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Published rows only, newest first, optionally narrowed to one language. The status filter
    /// is applied by the store, not by the caller: a public endpoint must not depend on the whole
    /// table being loaded and then narrowed in memory.
    /// </summary>
    Task<IEnumerable<MarketArticle>> GetPublishedAsync(string? language = null, CancellationToken ct = default);

    /// <summary>
    /// One published row by id, or null when the row is missing or not published — the same answer
    /// either way, so a guessed id cannot probe whether draft text exists.
    /// </summary>
    Task<MarketArticle?> GetPublishedByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The notes a home page rail should carry: one per subject, newest session first, each
    /// carrying the subject's move on that session, and only those clearing <paramref name="minMovePct"/>.
    ///
    /// Selection happens in the store, not here. The whole point of the list is that it stays
    /// small and that its membership does not depend on the reader's language, so neither the
    /// grouping nor the threshold may be pushed down to the caller.
    /// </summary>
    /// <param name="language">
    /// Required, and deliberately so: the contract is one note per subject, and an absent language
    /// would hand back the EN and the FR of every subject — two rows for one slot. Subjects are
    /// still chosen language-independently, so the two languages list the same subjects; a subject
    /// missing in one language shows fewer rows there rather than a different set.
    /// </param>
    /// <param name="minMovePct">Absolute move, in per-cent. A subject below it is dropped.</param>
    /// <param name="count">How many to return.</param>
    Task<IEnumerable<ArticleSubject>> GetSubjectsAsync(
        string language, decimal minMovePct, int count, CancellationToken ct = default);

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