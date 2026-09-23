using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

public interface ISourceReaderBuilder
{
    string SourceType { get; }
    ISourceReader Build(SourceConfig config);
}
