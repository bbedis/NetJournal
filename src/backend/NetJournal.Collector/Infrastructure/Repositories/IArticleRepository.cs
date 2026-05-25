using NetJournal.Collector.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Repositories;

public interface IArticleRepository
{
    Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default);
    Task<Article?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default);
}
