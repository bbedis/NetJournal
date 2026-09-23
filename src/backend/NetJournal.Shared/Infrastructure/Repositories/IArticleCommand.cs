using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Infrastructure.Repositories;

public interface IArticleCommand
{
    Task<IEnumerable<Article>> InsertUniqueAsync(IEnumerable<Article> articles, CancellationToken ct = default);
    Task UpdateAsync(Article article, CancellationToken ct = default);
}
