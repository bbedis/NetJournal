using System.ServiceModel.Syndication;
using System.Xml;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.RateLimiting;
using Polly;

namespace NetJournal.Collector.Infrastructure.Sources;

public sealed class RssReader(string url, string? sourceName, SourceConfig sourceConfig) : ISourceReader
{
    private const int MaxFeedBytes = 5 * 1024 * 1024;
    private readonly ResiliencePipeline _pipeline = RateLimiterFactory.Create(sourceConfig);
    private static readonly HttpClient s_httpClient = new();

    static RssReader()
    {
        s_httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("NetJournal-Collector/1.0");
        s_httpClient.Timeout = TimeSpan.FromSeconds(30);
    }

    public string SourceType => "rss";

    private static readonly XmlReaderSettings s_xmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = MaxFeedBytes
    };

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        byte[] contentBytes = await _pipeline.ExecuteAsync(async token =>
        {
            return await s_httpClient.GetByteArrayAsync(url, token);
        }, ct);

        if (contentBytes.Length > MaxFeedBytes)
            throw new InvalidDataException($"RSS feed exceeds the {MaxFeedBytes} byte limit.");

        using var stream = new MemoryStream(contentBytes);
        using var reader = XmlReader.Create(stream, s_xmlSettings);
        var feed = SyndicationFeed.Load(reader);

        return feed.Items
            .Take(maxItems)
            .Select(item =>
            {
                var articleContent = (item.Content as TextSyndicationContent)?.Text
                    ?? item.Summary?.Text
                    ?? "";

                return Article.New(
                    title: item.Title?.Text ?? "",
                    content: articleContent,
                    url: item.Id ?? item.Links.FirstOrDefault()?.Uri?.ToString() ?? "",
                    sourceName: sourceName ?? new Uri(url).Host,
                    sourceType: "rss",
                    publishedAt: item.PublishDate.DateTime);
            })
            .Where(a => !string.IsNullOrWhiteSpace(a.Url))
            .ToList();
    }
}
