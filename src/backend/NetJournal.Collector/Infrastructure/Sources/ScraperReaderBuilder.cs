using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

public class ScraperReaderBuilder : ISourceReaderBuilder
{
    public string SourceType => "scraper";

    public ISourceReader Build(SourceConfig config)
    {
        return new Scraper(config.Url, config.Name, config);
    }
}
