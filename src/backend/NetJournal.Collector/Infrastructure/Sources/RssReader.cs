using System.Globalization;
using System.IO;
using CodeHollow.FeedReader;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Sources;

// RSS/Atom/JSON-feed reader: keeps only the feed parse. The conditional GET, 304/cooldown
// handling, the 5 MiB guard and the honest User-Agent now live in the injected
// <see cref="ConditionalFetcher"/>.
public sealed class RssReader(string url, string? sourceName, SourceConfig sourceConfig, ConditionalFetcher fetcher)
    : ISourceReader
{
    public string SourceType => "rss";

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var result = await fetcher.FetchAsync(ct);
        if (result.Kind != FetchResultKind.Content || result.Content is null)
            return [];

        // Feed dates (e.g. pubDate "Mon, 01 Jan 2020 00:00:00 +0200") are parsed under the current
        // thread culture, so a host locale (e.g. fr-FR) could misparse a valid feed. Pin
        // InvariantCulture around the synchronous parse: the window holds no await, so under the
        // parallel fan-out each task sets and restores on its own thread — no interleaving, no
        // cross-task clobbering.
        //
        // CodeHollow.FeedReader parses RSS/Atom/JSON dates (RFC-1123 / RFC-3339 incl. "UTC",
        // "+0200", "-0500") to the correct UTC *value*, but PublishingDate leaves the DateTime's
        // Kind as Local/Unspecified. Storing that into a Postgres timestamptz would let Npgsql
        // reinterpret it by Kind, so we stamp the instant as Utc (SpecifyKind, NOT ToUniversalTime:
        // the value is already UTC, so a convert would double-shift). This replaced the built-in
        // System.ServiceModel.Syndication parser, which accepted only the "GMT"/"Z" designators and
        // threw XmlException on real-world "UTC"/offset pubDates, silently dropping the whole feed.
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var feed = FeedReader.ReadFromStream(new MemoryStream(result.Content));
            return feed.Items
                .Take(maxItems)
                .Select(item =>
                {
                    var content = string.IsNullOrWhiteSpace(item.Content)
                        ? item.Description
                        : item.Content;

                    return Article.New(
                        title: item.Title ?? "",
                        content: content ?? "",
                        url: item.Link ?? item.Id ?? "",
                        sourceName: sourceName ?? new Uri(url).Host,
                        sourceType: "rss",
                        publishedAt: ToUtcInstant(item.PublishingDate));
                })
                .Where(a => !string.IsNullOrWhiteSpace(a.Url))
                .ToList();
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    // CodeHollow returns the correct UTC value but a non-Utc Kind; stamp it Utc so the stored
    // instant is unambiguous for the Postgres timestamptz column.
    private static DateTime? ToUtcInstant(DateTime? published)
        => published is null
            ? null
            : DateTime.SpecifyKind(published.Value, DateTimeKind.Utc);
}
