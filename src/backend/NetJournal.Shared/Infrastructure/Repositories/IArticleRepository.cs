using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Infrastructure.Repositories;

public interface IArticleRepository
{
    Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default);
    Task<Article?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Article?> GetByUrlAsync(string url, CancellationToken ct = default);
    Task UpdateAsync(Article article, CancellationToken ct = default);
}
