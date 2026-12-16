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
}