using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

public interface ISourceReaderFactory
{
    ISourceReader Create(SourceConfig config);
}
