using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Collector.Domain.Entities;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure.RateLimiting;
using Polly;
using NetJournal.Collector.Infrastructure.Sources;

namespace NetJournal.Collector.Infrastructure.Sources;

public class ApiReader : ISourceReader
{
    private static readonly HttpClient s_httpClient = new();

    static ApiReader()
    {
        s_httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("NetJournal-Collector/1.0");
    }

    private readonly Uri _url;
    private readonly string _sourceName;
    private readonly Dictionary<string, string> _queryParameters;
    private readonly ResiliencePipeline _pipeline;

    public string SourceType => "api";

    public ApiReader(string url, string? sourceName, SourceConfig sourceConfig, Dictionary<string, string>? queryParameters = null)
    {
        _url = new(url);
        _sourceName = sourceName ?? _url.Host;
        _queryParameters = queryParameters ?? [];
        _pipeline = RateLimiterFactory.Create(sourceConfig);
    }

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var queryString = BuildQueryString();
        var response = await _pipeline.ExecuteAsync(async token =>
            await s_httpClient.GetStringAsync($"{_url}?{queryString}", token), ct);

        var json = JsonDocument.Parse(response);
        var articles = ExtractArticles(json);

        return articles.Take(maxItems);
    }

    private string BuildQueryString()
    {
        var pairs = _queryParameters.Select(kvp => $"{kvp.Key}={Uri.EscapeDataString(kvp.Value)}");
        return string.Join("&", pairs);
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
                sourceName: _sourceName,
                sourceType: "api",
                publishedAt: publishedAt);
        }
    }
}
