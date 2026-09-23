using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Infrastructure.Repositories;

public interface IArticleRepository : IArticleQuery, IArticleCommand
{
}
