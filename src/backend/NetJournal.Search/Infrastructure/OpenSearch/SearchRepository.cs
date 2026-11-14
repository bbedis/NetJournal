using System.Text.Json;
using Microsoft.Extensions.Options;
using NetJournal.Search.Application;
using NetJournal.Shared.Domain.Entities;
using OpenSearch.Client;

namespace NetJournal.Search.Infrastructure.OpenSearch;

/// <summary>
/// Document shape indexed into OpenSearch — matches the index mapping.
/// </summary>
public class SearchDocument
{
    public Guid Id { get; set; }
    public string? Title { get; set; }
    public string? Content { get; set; }
    public string? Url { get; set; }
    public string? SourceName { get; set; }
    public string? SourceType { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime CollectedAt { get; set; }
    public string? Status { get; set; }
    public SearchMetadata Metadata { get; set; } = new();
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class SearchRepository : ISearchRepository
{
    private static readonly JsonDocument s_emptyMetadataDoc = JsonDocument.Parse("{}");
    private readonly OpenSearchClient _client;
    private readonly string _indexName;

    public SearchRepository(IOptions<SearchOptions> options, string? openSearchUrl = null)
    {
        _indexName = options.Value.IndexName ?? "netjournal-articles";
        var esUrl = openSearchUrl ?? "http://localhost:9200";
        var settings = new ConnectionSettings(new Uri(esUrl));
        _client = new OpenSearchClient(settings);
    }

    public async Task IndexAsync(Article article, CancellationToken ct = default)
    {
        var metadata = article.Metadata?.RootElement;

        // The article metadata stored in Postgres is the raw `System.Text.Json` default
        // serialisation of EntityMetadata, so its keys are PascalCase (Companies/Persons/…).
        // Lookups are case-tolerant (see TryGetProp) so the index side never silently drops a
        // facet to [] because of a casing mismatch — that was the empty-facets bug.
        var searchMetadata = new SearchMetadata
        {
            Companies = SplitJsonArray(metadata, "Companies"),
            Persons = SplitJsonArray(metadata, "Persons"),
            Countries = SplitJsonArray(metadata, "Countries"),
            Cities = SplitJsonArray(metadata, "Cities"),
            Events = SplitJsonArray(metadata, "Events"),
            Tags = SplitJsonArray(metadata, "Tags"),
            EventDate = GetJsonProperty<string>(metadata, "EventDate")
        };

        var doc = new SearchDocument
        {
            Id = article.Id,
            Title = article.Title,
            Content = article.Content,
            Url = article.Url,
            SourceName = article.SourceName,
            SourceType = article.SourceType,
            PublishedAt = article.PublishedAt,
            CollectedAt = article.CollectedAt,
            Status = article.Status,
            Metadata = searchMetadata,
            CreatedAt = article.CreatedAt,
            UpdatedAt = article.UpdatedAt
        };

        var indexResponse = await _client.IndexAsync(
            doc,
            i => i.Index(_indexName).Id(article.Id.ToString()),
            ct);

        if (!indexResponse.IsValid)
        {
            throw new InvalidOperationException(
                $"Failed to index article {article.Id}: {indexResponse.DebugInformation}");
        }
    }

    public async Task<Article?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var getResponse = await _client.GetAsync<SearchDocument>(
            id,
            g => g.Index(_indexName),
            ct);

        if (!getResponse.IsValid || getResponse.Source == null)
            return null;

        return MapToArticle(getResponse.Source);
    }

    public async Task<SearchResult> SearchAsync(ArticleSearchQuery query, CancellationToken ct = default)
    {
        var searchResponse = await _client.SearchAsync<SearchDocument>(s => s
            .Index(_indexName)
            .Size(query.PageSize)
            .Query(q => q
                .Bool(b =>
                {
                    // Full-text search on title/content
                    if (!string.IsNullOrWhiteSpace(query.Query))
                    {
                        b.Must(m => m
                            .MultiMatch(mm => mm
                                .Fields(fms => fms
                                    .Field(f => f.Title.Suffix("keyword"), 2.0f)
                                    .Field(f => f.Content))
                                .Query(query.Query!)
                            ));
                    }

                    // Keyword filters (exact match on keyword fields)
                    if (query.Companies != null && query.Companies.Length > 0)
                        b.Filter(f => f.Terms(t => t.Field(ff => ff.Metadata.Companies.Suffix("keyword")).Terms(query.Companies)));
                    if (query.Persons != null && query.Persons.Length > 0)
                        b.Filter(f => f.Terms(t => t.Field(ff => ff.Metadata.Persons.Suffix("keyword")).Terms(query.Persons)));
                    if (query.Countries != null && query.Countries.Length > 0)
                        b.Filter(f => f.Terms(t => t.Field(ff => ff.Metadata.Countries.Suffix("keyword")).Terms(query.Countries)));
                    if (query.Cities != null && query.Cities.Length > 0)
                        b.Filter(f => f.Terms(t => t.Field(ff => ff.Metadata.Cities.Suffix("keyword")).Terms(query.Cities)));
                    if (query.Events != null && query.Events.Length > 0)
                        b.Filter(f => f.Terms(t => t.Field(ff => ff.Metadata.Events.Suffix("keyword")).Terms(query.Events)));
                    if (query.Tags != null && query.Tags.Length > 0)
                        b.Filter(f => f.Terms(t => t.Field(ff => ff.Metadata.Tags.Suffix("keyword")).Terms(query.Tags)));

                    // Date range filter. Dates are read as UTC days (storage is
                    // TimestampTz/UTC): From = start of that day, To = end of that day, so
                    // "from 2026-01-01 to 2026-01-02" is inclusive of both days and not
                    // shifted by the server's local time zone.
                    if (DateTime.TryParse(query.FromDate, out var from))
                        b.Filter(f => f.DateRange(dr => dr.Field(d => d.PublishedAt).GreaterThanOrEquals(from.Date)));
                    if (DateTime.TryParse(query.ToDate, out var to))
                        b.Filter(f => f.DateRange(dr => dr.Field(d => d.PublishedAt).LessThan(to.Date.AddDays(1))));

                    return b;
                }))
            .From((query.Page - 1) * query.PageSize)
            .Aggregations(a => a
                .Terms("fac_companies", t => t.Field(f => f.Metadata.Companies.Suffix("keyword")).Size(50))
                .Terms("fac_persons", t => t.Field(f => f.Metadata.Persons.Suffix("keyword")).Size(50))
                .Terms("fac_countries", t => t.Field(f => f.Metadata.Countries.Suffix("keyword")).Size(50))
                .Terms("fac_cities", t => t.Field(f => f.Metadata.Cities.Suffix("keyword")).Size(50))
                .Terms("fac_events", t => t.Field(f => f.Metadata.Events.Suffix("keyword")).Size(50))
                .Terms("fac_tags", t => t.Field(f => f.Metadata.Tags.Suffix("keyword")).Size(50))
            ));

        var hits = searchResponse.Documents.ToList();
        var total = (int)searchResponse.Total;

        var facets = new SearchFacets(
            ExtractTermsKeys(searchResponse, "fac_companies"),
            ExtractTermsKeys(searchResponse, "fac_persons"),
            ExtractTermsKeys(searchResponse, "fac_countries"),
            ExtractTermsKeys(searchResponse, "fac_cities"),
            ExtractTermsKeys(searchResponse, "fac_events"),
            ExtractTermsKeys(searchResponse, "fac_tags"));

        // Map back to Article entities
        var articles = hits.Select(MapToArticle).ToList();

        return new SearchResult(articles, total, facets);
    }

    // Case-tolerant lookup: the DB jsonb is PascalCase (STJ default) but we don't want a casing
    // drift to silently empty a facet, so try the exact name first, then fall back to a
    // case-insensitive scan of the object's properties.
    private static JsonElement? TryGetProp(JsonElement? element, string propertyName)
    {
        if (element == null || element.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (element.Value.TryGetProperty(propertyName, out var exact))
            return exact;
        foreach (var prop in element.Value.EnumerateObject())
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                return prop.Value;
        return null;
    }

    private static string[] SplitJsonArray(JsonElement? element, string propertyName)
    {
        var prop = TryGetProp(element, propertyName);
        if (prop == null || prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() == 0)
            return [];
        return prop.Value.EnumerateArray()
            .Select(e => e.GetString() ?? "")
            .Where(s => !string.IsNullOrEmpty(s))
            .ToArray();
    }

    private static T? GetJsonProperty<T>(JsonElement? element, string propertyName)
    {
        var prop = TryGetProp(element, propertyName);
        if (prop == null)
            return default;
        return prop.Value.ValueKind == JsonValueKind.String
            ? (T)(object)prop.Value.GetString()!
            : default;
    }

    private static string[] ExtractTermsKeys(ISearchResponse<SearchDocument> response, string key)
    {
        var terms = response.Aggregations.Terms(key);
        return terms?.Buckets?
            .Select(b => b.Key?.ToString() ?? "")
            .Where(k => !string.IsNullOrEmpty(k))
            .ToArray() ?? [];
    }

    private static Article MapToArticle(SearchDocument doc)
    {
        // Directly serialize POCO to JsonDocument in-memory without string allocation
        var metadata = doc.Metadata != null
            ? JsonSerializer.SerializeToDocument(doc.Metadata)
            : s_emptyMetadataDoc;

        return new Article(
            Id: doc.Id,
            Title: doc.Title ?? "",
            Content: doc.Content ?? "",
            Url: doc.Url ?? "",
            SourceName: doc.SourceName ?? "",
            SourceType: doc.SourceType ?? "",
            PublishedAt: doc.PublishedAt,
            CollectedAt: doc.CollectedAt,
            Status: doc.Status ?? "",
            Metadata: metadata,
            CreatedAt: doc.CreatedAt,
            UpdatedAt: doc.UpdatedAt ?? DateTime.UtcNow);
    }
}
