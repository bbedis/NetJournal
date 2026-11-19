using System.Globalization;
using System.ServiceModel.Syndication;
using System.Xml;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Sources;

// RSS feed reader: keeps only the XML parse. The conditional GET, 304/cooldown handling, the
// 5 MiB guard and the honest User-Agent now live in the injected <see cref="ConditionalFetcher"/>.
public sealed class RssReader(string url, string? sourceName, SourceConfig sourceConfig, ConditionalFetcher fetcher)
    : ISourceReader
{
    public string SourceType => "rss";

    private static readonly XmlReaderSettings s_xmlSettings = new()
    {
        // Security: forbid DTD resolution (XXE) entirely.
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var result = await fetcher.FetchAsync(ct);
        if (result.Kind != FetchResultKind.Content || result.Content is null)
            return [];

        // Feed dates (e.g. pubDate "Mon, 01 Jan 2020 …") are parsed under the current thread
        // culture, so a host locale (e.g. fr-FR) would throw on a valid feed. Pin
        // InvariantCulture around the synchronous load+parse: the date is parsed AT load time
        // (SyndicationItem caches it), so the pin must wrap SyndicationFeed.Load, not just the
        // later .Items access. The window holds no await, so under the parallel fan-out each task
        // sets and restores on its own thread — no interleaving, no cross-task clobbering.
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            using var stream = new MemoryStream(result.Content);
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
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }
}
