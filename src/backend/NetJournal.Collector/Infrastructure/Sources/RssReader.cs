using System.ServiceModel.Syndication;
using System.Xml;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.RateLimiting;
using Polly;

namespace NetJournal.Collector.Infrastructure.Sources;

public sealed class RssReader(string url, string? sourceName, SourceConfig sourceConfig) : ISourceReader
{
    private static readonly HttpClient s_httpClient = new();

    static RssReader()
    {
        s_httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("NetJournal-Collector/1.0");
    }

    private readonly ResiliencePipeline _pipeline = RateLimiterFactory.Create(sourceConfig);

    public string SourceType => "rss";

    private static readonly XmlReaderSettings s_xmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024
    };

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var xml = await _pipeline.ExecuteAsync(async token =>
            await s_httpClient.GetStringAsync(url, token), ct);

        using var stringReader = new System.IO.StringReader(xml);
        using var reader = XmlReader.Create(stringReader, s_xmlSettings);
        var feed = SyndicationFeed.Load(reader);

        return feed.Items
            .Take(maxItems)
            .Select(item =>
            {
                var content = (item.Content as TextSyndicationContent)?.Text
                    ?? item.Summary?.Text
                    ?? "";

                return Article.New(
                    title: item.Title?.Text ?? "",
                    content: content,
                    url: item.Id ?? item.Links.FirstOrDefault()?.Uri?.ToString() ?? "",
                    sourceName: sourceName ?? new Uri(url).Host,
                    sourceType: "rss",
                    publishedAt: item.PublishDate.DateTime);
            })
            .Where(a => !string.IsNullOrWhiteSpace(a.Url))
            .ToList();
    }
}
