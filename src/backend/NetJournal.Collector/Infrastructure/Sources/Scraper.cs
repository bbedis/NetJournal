using HtmlAgilityPack;
using System.Text.Json;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.RateLimiting;
using Polly;
using NetJournal.Collector.Infrastructure.Sources;

namespace NetJournal.Collector.Infrastructure.Sources;

public class Scraper : ISourceReader
{
    private static readonly HttpClient s_httpClient = new();

    static Scraper()
    {
        s_httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("NetJournal-Collector/1.0");
    }

    private readonly Uri _url;
    private readonly string _sourceName;
    private readonly string? _cssSelector;
    private readonly string? _articleXpath;
    private readonly ResiliencePipeline _pipeline;

    public string SourceType => "scraper";

    public Scraper(string url, string? sourceName, SourceConfig sourceConfig)
    {
        _url = new(url);
        _sourceName = sourceName ?? _url.Host;
        _cssSelector = sourceConfig.CssSelector;
        _articleXpath = sourceConfig.ArticleXpath;
        _pipeline = RateLimiterFactory.Create(sourceConfig);
    }

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var html = await _pipeline.ExecuteAsync(async token =>
            await s_httpClient.GetStringAsync(_url, token), ct);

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
