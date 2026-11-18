using System.Text.RegularExpressions;
using HtmlAgilityPack;
using NetJournal.Annotator.Application;

namespace NetJournal.Annotator.Infrastructure.Fetching;

/// <summary>
/// HTTP + HTML body extractor. <see cref="FetchAndCleanAsync"/> fetches the page through the
/// injected <see cref="HttpClient"/> (transient failures propagate so the caller retries) and
/// <see cref="Clean"/> reduces the HTML to readable text: drop non-content nodes, prefer an
/// &lt;article&gt;/&lt;main&gt; container, else fall back to the page's &lt;p&gt; blocks, then
/// collapse whitespace. <see cref="HtmlAgilityPack"/> stays confined to this file — the abstraction
/// rule (third-party libs never leak into the application layer) is honoured by
/// <see cref="IArticleBodyFetcher"/>.
/// </summary>
public sealed class HtmlArticleBodyFetcher(HttpClient http) : IArticleBodyFetcher
{
    public async Task<string> FetchAndCleanAsync(string url, CancellationToken ct = default)
    {
        // A non-2xx (429/5xx) or a network/timeout fault surfaces as HttpRequestException here and
        // propagates to the caller, which routes it to the retry path — never a terminal skip.
        var html = await http.GetStringAsync(url, ct);
        return Clean(html);
    }

    /// <summary>
    /// Pure HTML→text reduction. Public + side-effect-free so it is unit-testable without any HTTP.
    /// </summary>
    public static string Clean(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        // Strip non-content so the extracted text carries no menu/script/footer noise.
        var noise = doc.DocumentNode.SelectNodes(
            ".//script|.//style|.//nav|.//header|.//footer|.//aside|.//noscript|.//form");
        if (noise is not null)
            foreach (var node in noise)
                node.Remove();

        var container =
            doc.DocumentNode.SelectSingleNode(".//article")
            ?? doc.DocumentNode.SelectSingleNode(".//main");

        string text;
        if (container is { InnerText.Length: > 0 })
            text = container.InnerText;
        else
            text = string.Join(
                "\n",
                doc.DocumentNode.Descendants("p")
                    .Where(p => !string.IsNullOrWhiteSpace(p.InnerText))
                    .Select(p => p.InnerText));

        return Regex.Replace(text, @"\s+", " ").Trim();
    }
}
