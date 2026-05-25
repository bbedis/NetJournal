using NetJournal.Collector.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Sources;

public interface ISourceReader
{
    string SourceType { get; }
    Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default);
}
