using System.Text;
using HtmlAgilityPack;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;

namespace NetJournal.Collector.Infrastructure.Sources;

// HTML scraper: keeps only the HTML parse. The conditional GET, 304/cooldown handling, the
// 5 MiB guard, the per-instance HttpClient and the honest User-Agent now live in the injected
// <see cref="ConditionalFetcher"/>. A short anti-bot jitter runs BEFORE the GET — off the
// insert/publish path — so parallel scrapers stagger rather than hammer a source in lockstep.
public sealed class Scraper(string url, string? sourceName, SourceConfig sourceConfig, ConditionalFetcher fetcher)
    : ISourceReader
{
    private readonly Uri _url = new(url);
    private readonly string _sourceName = sourceName ?? new Uri(url).Host;
    private readonly string? _cssSelector = sourceConfig.CssSelector;
    private readonly string? _articleXpath = sourceConfig.ArticleXpath;

    public string SourceType => "scraper";

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        // Anti-bot jitter: a short random pre-GET delay, off the DB/publish path. Ranged so
        // concurrent scrapers stagger their requests instead of firing in lockstep.
        await Task.Delay(ResolveJitter(), ct);

        var result = await fetcher.FetchAsync(ct);
        if (result.Kind != FetchResultKind.Content || result.Content is null)
            return [];

        var html = Encoding.UTF8.GetString(result.Content);
        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var nodes = ResolveArticleNodes(doc);

        var articles = new List<Article>();
        var seenUrls = new HashSet<string>();

        foreach (var node in nodes.Take(maxItems * 3))
        {
            var href = node.GetAttributeValue("href", "");
            if (string.IsNullOrWhiteSpace(href) || seenUrls.Contains(href))
                continue;

            seenUrls.Add(href);
            var absoluteUrl = href.StartsWith("http://", StringComparison.Ordinal) || href.StartsWith("https://", StringComparison.Ordinal)
                ? href
                : new Uri(_url, href).ToString();

            articles.Add(Article.New(
                title: node.InnerText.Trim(),
                content: "",
                url: absoluteUrl,
                sourceName: _sourceName,
                sourceType: "scraper",
                publishedAt: null));
        }

        return articles.Take(maxItems);
    }

    // Anti-bot jitter range: a short pre-GET delay (2..5 s), ranged so concurrent scrapers
    // stagger. Testable via InternalsVisibleTo (bounded check, without waiting a real delay).
    internal static TimeSpan ResolveJitter() => TimeSpan.FromSeconds(Random.Shared.Next(2, 6));

    private HtmlNode[] ResolveArticleNodes(HtmlDocument doc)
    {
        // Try CSS selector first if configured
        if (!string.IsNullOrWhiteSpace(_cssSelector))
        {
            var nodes = doc.DocumentNode.SelectNodes($"//*[@class='{_cssSelector}']");
            if (nodes?.Any() == true)
                return nodes.ToArray();
        }

        // Try XPath if configured
        if (!string.IsNullOrWhiteSpace(_articleXpath))
        {
            var nodes = doc.DocumentNode.SelectNodes(_articleXpath);
            if (nodes?.Any() == true)
                return nodes.ToArray();
        }

        // Fallback to generic heuristics when a source has no CSS selector / XPath.
        // shortcut: the /YYYY terms are a fixed list — extend them (or set ArticleXpath per
        // source) when a date-keyed source stops matching. Prefer configuring ArticleXpath.
        return doc.DocumentNode.SelectNodes(
                "//a[contains(@href, '/a/') or contains(@href, '/article/') or contains(@href, '/2026') or contains(@href, '/2025')]")
            ?.ToArray() ?? [];
    }
}
