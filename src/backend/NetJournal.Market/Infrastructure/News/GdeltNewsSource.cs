using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.News;

namespace NetJournal.Market.Infrastructure.News;

/// <summary>
/// GDELT DOC 2.0 (https://api.gdeltproject.org/api/v2/doc/doc) — free, key-less, so it fits the
/// project's "autonomous and free sources" rule. This is the ONLY place that knows GDELT's shape;
/// callers depend on <see cref="INewsSource"/>. A failed or malformed response yields an empty
/// list, never an exception: the news context is an enrichment, and a dead provider must not stop
/// a market pass.
/// </summary>
public sealed class GdeltNewsSource(
    IConfiguration config,
    ILogger<GdeltNewsSource> logger,
    HttpClient http) : INewsSource
{
    private const string DefaultEndpoint = "https://api.gdeltproject.org/api/v2/doc/doc";

    public async Task<IEnumerable<Article>> SearchAsync(
        string term, DateTime? sinceUtc, int limit, CancellationToken ct = default)
    {
        if (limit <= 0 || string.IsNullOrWhiteSpace(term))
            return Array.Empty<Article>();

        var endpoint = config["Market:News:Gdelt:Endpoint"] ?? DefaultEndpoint;

        try
        {
            var url = $"{endpoint}?query={Uri.EscapeDataString(term)}" +
                      "&mode=ArtList&format=json&maxrecords=" + limit.ToString();
            if (sinceUtc is { } since)
                url += $"&timespan={since:yyyyMMddHHmmss}";

            using var response = await http.GetAsync(url, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "GDELT returned {Status} for '{Term}' — no external sources", (int)response.StatusCode, term);
                return Array.Empty<Article>();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

            if (!document.RootElement.TryGetProperty("articles", out var articles))
                return Array.Empty<Article>();

            return articles.EnumerateArray()
                .Select(MapArticle)
                .Where(a => a is not null)
                .Select(a => a!)
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "GDELT lookup failed for '{Term}' — no external sources", term);
            return Array.Empty<Article>();
        }
    }

    private static Article? MapArticle(JsonElement element)
    {
        string? Read(string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        var title = Read("title");
        var url = Read("url");
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(url))
            return null;

        // GDELT stamps seendate as YYYYMMDDTHHMMSSZ. AssumeUniversal alone hands back a
        // local-kind DateTime (12:00Z became 13:00 on a CET host); AdjustToUniversal keeps the
        // instant, which is what the timestamptz column needs.
        DateTime? publishedAt = DateTime.TryParseExact(
            Read("seendate"), "yyyyMMdd'T'HHmmss'Z'",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal
                | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

        return Article.New(
            title,
            content: string.Empty,
            url,
            sourceName: Read("source") ?? Read("domain") ?? "GDELT",
            sourceType: "gdelt",
            publishedAt: publishedAt);
    }
}