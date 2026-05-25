using HtmlAgilityPack;
using System.Text.Json;
using NetJournal.Collector.Domain.Entities;
using NetJournal.Collector.Infrastructure.Sources;

namespace NetJournal.Collector.Infrastructure.Sources;

public class Scraper : ISourceReader
{
    private readonly Uri _url;
    private readonly string _sourceName;
    private readonly int _rateLimit;

    public string SourceType => "scraper";

    public Scraper(string url, string? sourceName, int rateLimit)
    {
        _url = new(url);
        _sourceName = sourceName ?? _url.Host;
        _rateLimit = rateLimit;
    }

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.Add("User-Agent", "NetJournal-Collector/1.0");

        await Task.Delay(1000 / _rateLimit, ct);

        var html = await client.GetStringAsync(_url, ct);

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var nodes = doc.DocumentNode.SelectNodes(
            "//a[contains(@href, '/a/') or contains(@href, '/article/') or contains(@href, '/2026') or contains(@href, '/2025')]")
            ?.ToArray() ?? [];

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
}
