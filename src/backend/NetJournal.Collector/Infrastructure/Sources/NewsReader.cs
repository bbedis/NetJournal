using System.Globalization;
using System.Text.Json;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Collector.Infrastructure.Sources;

/// <summary>
/// Where an article lives in a provider's JSON. Every path below was read off a LIVE response
/// on 2026-12-20, not off a docs page — see <see cref="NewsReaderBuilder"/> for the evidence
/// and for the two providers that were deliberately left out.
/// </summary>
public sealed record NewsShape(
    string[] Path,      // dotted path from the root to the article array
    string Title,
    string Url,
    string[] Body,      // dotted paths, first non-empty wins (longest context for the LLM)
    string? Source = null,
    string? Date = null);

/// <summary>
/// News/article reader: keeps only the JSON parse, like <see cref="ApiReader"/>. The providers
/// differ in nothing but where their fields sit, so one parse serves all of them and the
/// differences live in the <see cref="NewsShape"/> table in <see cref="NewsReaderBuilder"/>.
/// A shape that does not match the live response throws rather than yielding nothing: an empty
/// article list and a broken parser look identical from the outside, and the second one would
/// otherwise burn a daily quota while looking like a quiet day.
/// </summary>
public sealed class NewsReader(string provider, NewsShape shape, string? sourceName, ConditionalFetcher fetcher)
    : ISourceReader
{
    public string SourceType => "news";

    public async Task<IEnumerable<Article>> FetchAsync(int maxItems, CancellationToken ct = default)
    {
        var result = await fetcher.FetchAsync(ct);
        if (result.Kind != FetchResultKind.Content || result.Content is null)
            return [];

        using var json = JsonDocument.Parse(result.Content);
        var items = Resolve(json.RootElement, shape.Path);
        if (items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(
                $"News provider '{provider}' did not return an array at '{string.Join('.', shape.Path)}'.");

        // Materialised inside the using: Enumerate is lazy, and a deferred enumeration would
        // read the document after it is disposed.
        return Enumerate(items).Take(maxItems).ToList();
    }

    private IEnumerable<Article> Enumerate(JsonElement items)
    {
        foreach (var item in items.EnumerateArray())
        {
            var url = Text(item, shape.Url);
            if (string.IsNullOrWhiteSpace(url))
                continue;

            yield return Article.New(
                title: Text(item, shape.Title),
                content: FirstNonEmpty(item, shape.Body),
                url: url,
                // The publisher the provider names is what the generated article cites; the
                // configured source name is only the fallback when a response omits it.
                sourceName: Text(item, shape.Source) is { Length: > 0 } publisher
                    ? publisher
                    : sourceName ?? "",
                sourceType: "news",
                publishedAt: ParseDate(item, shape.Date));
        }
    }

    // Walks a dotted path; an absent segment yields the default (Undefined) element, which the
    // callers treat as "no value" rather than as an error.
    private static JsonElement Resolve(JsonElement root, string[] path)
    {
        var current = root;
        foreach (var segment in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                return default;
        }

        return current;
    }

    private static string Text(JsonElement item, string? path)
        => path is null ? "" : Resolve(item, path.Split('.')).GetString() ?? "";

    private static string FirstNonEmpty(JsonElement item, string[] paths)
    {
        foreach (var path in paths)
        {
            var value = Text(item, path);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return "";
    }

    // The four live shapes disagree on dates: ISO-8601 with a zone (Marketaux, Guardian),
    // unix seconds (Finnhub), and a bare "YYYY-MM-DD HH:MM:SS" whose zone a sibling field
    // names (NewsData). One tolerant parse covers all three instead of a per-shape format.
    private static DateTime? ParseDate(JsonElement item, string? path)
    {
        if (path is null)
            return null;

        var element = Resolve(item, path.Split('.'));
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var unix))
            return DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;

        var raw = element.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
                   DateTimeStyles.AssumeUniversal, out var zoned)
            ? zoned.UtcDateTime
            : DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var naive)
                ? naive
                : null;
    }
}