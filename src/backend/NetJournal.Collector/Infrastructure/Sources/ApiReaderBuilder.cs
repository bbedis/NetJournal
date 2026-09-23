using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

public class ApiReaderBuilder : ISourceReaderBuilder
{
    public string SourceType => "api";

    public ISourceReader Build(SourceConfig config)
    {
        return new ApiReader(config.Url, config.Name, config);
    }
}
