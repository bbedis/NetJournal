using System.Text.Json;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Sources;

// JSON API reader: keeps only the JSON parse. The conditional GET, 304/cooldown handling, the
// 5 MiB guard and the honest User-Agent now live in the injected <see cref="ConditionalFetcher"/>.
public sealed class ApiReader(string url, string? sourceName, SourceConfig sourceConfig, ConditionalFetcher fetcher)
    : ISourceReader
{
    public string SourceType => "api";

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var result = await fetcher.FetchAsync(ct);
        if (result.Kind != FetchResultKind.Content || result.Content is null)
            return [];

        var json = JsonDocument.Parse(result.Content);
        return ExtractArticles(json).Take(maxItems);
    }

    private IEnumerable<Article> ExtractArticles(JsonDocument json)
    {
        var root = json.RootElement;
        var items = root.TryGetProperty("articles", out var a) ? a :
                    root.TryGetProperty("data", out var d) ? d :
                    root;

        if (items.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in items.EnumerateArray())
        {
            var url = item.TryGetProperty("url", out var u) ? u.GetString() :
                      item.TryGetProperty("link", out var l) ? l.GetString() : null;
            if (string.IsNullOrWhiteSpace(url))
                continue;

            DateTime? publishedAt = null;
            if (item.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String)
                publishedAt = DateTime.Parse(pa.GetString() ?? "");
            else if (item.TryGetProperty("publishedDate", out var pd) && pd.ValueKind == JsonValueKind.String)
                publishedAt = DateTime.Parse(pd.GetString() ?? "");

            var content = "";
            if (item.TryGetProperty("description", out var desc))
                content = desc.GetString() ?? "";
            else if (item.TryGetProperty("body", out var b))
                content = b.GetString() ?? "";

            yield return Article.New(
                title: item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                content: content,
                url: url,
                sourceName: sourceName,
                sourceType: "api",
                publishedAt: publishedAt);
        }
    }
}
