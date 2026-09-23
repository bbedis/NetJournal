using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

public class RssReaderBuilder : ISourceReaderBuilder
{
    public string SourceType => "rss";

    public ISourceReader Build(SourceConfig config)
    {
        return new RssReader(config.Url, config.Name, config);
    }
}
