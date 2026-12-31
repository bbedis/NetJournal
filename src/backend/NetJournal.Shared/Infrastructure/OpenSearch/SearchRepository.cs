using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NetJournal.Shared.Application;
using NetJournal.Shared.Domain.Entities;
using OpenSearch.Client;

namespace NetJournal.Shared.Infrastructure.OpenSearch;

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
            EventDate = CompleteDate(GetJsonProperty<string>(metadata, "EventDate"))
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

    public async Task<bool> IndexExistsAsync(CancellationToken ct = default)
    {
        // Throws when the cluster is unreachable — deliberately not swallowed, so a caller can
        // distinguish a missing index from an unreachable one.
        // No CancellationToken overload on this call in OpenSearch.Client 1.8.0: the second
        // parameter is a descriptor selector, not a token.
        var response = await _client.Indices.ExistsAsync(_indexName);
        return response.Exists;
    }

    public async Task<SearchResult> SearchAsync(ArticleSearchQuery query, CancellationToken ct = default)
    {
        var searchResponse = await _client.SearchAsync<SearchDocument>(s => s
            .Index(_indexName)
            .Size(query.PageSize)
            // Without this OpenSearch stops counting at 10000 and answers {value: 10000, relation:
            // "gte"}, so the console reads a ceiling instead of a total. The index itself is never
            // capped — only the reported count is.
            .TrackTotalHits(true)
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

                    // Keyword filters (exact match on keyword fields) + date drilldown range.
                    //
                    // ⚠️ OpenSearch.Client 1.8.0 bug: BoolQueryDescriptor.Filter(params …) REPLACES
                    // the filter list on every call instead of appending — a second call silently
                    // drops the clauses of the first (e.g. companies + date → only the date range
                    // survived on the wire, keyword filters were no-ops). All filter selectors are
                    // therefore collected and emitted in a SINGLE Filter() call.
                    //
                    // Date drilldown — UNIFIED model (design REV 2026-11-15): the drilled range
                    // lives in the MAIN bool (where fromDate/toDate used to be), not in a
                    // post_filter. So every aggregation below is recomputed over the filtered set
                    // and reflects the active filters — year=2026 → fac_years=[2026], exactly like
                    // a keyword facet. No parent level selected → no date clause, search unchanged.
                    var filters = new List<Func<QueryContainerDescriptor<SearchDocument>, QueryContainer>>();
                    if (query.Companies is { Length: > 0 })
                        filters.Add(f => f.Terms(t => t.Field(ff => ff.Metadata.Companies.Suffix("keyword")).Terms(query.Companies)));
                    if (query.Persons is { Length: > 0 })
                        filters.Add(f => f.Terms(t => t.Field(ff => ff.Metadata.Persons.Suffix("keyword")).Terms(query.Persons)));
                    if (query.Countries is { Length: > 0 })
                        filters.Add(f => f.Terms(t => t.Field(ff => ff.Metadata.Countries.Suffix("keyword")).Terms(query.Countries)));
                    if (query.Cities is { Length: > 0 })
                        filters.Add(f => f.Terms(t => t.Field(ff => ff.Metadata.Cities.Suffix("keyword")).Terms(query.Cities)));
                    if (query.Events is { Length: > 0 })
                        filters.Add(f => f.Terms(t => t.Field(ff => ff.Metadata.Events.Suffix("keyword")).Terms(query.Events)));
                    if (query.Tags is { Length: > 0 })
                        filters.Add(f => f.Terms(t => t.Field(ff => ff.Metadata.Tags.Suffix("keyword")).Terms(query.Tags)));

                    var (gte, lt) = DateDrilldown.BuildDateRange(query.Year, query.Month, query.Day);
                    if (gte is not null)
                        filters.Add(f => f.DateRange(dr => dr
                            .Field(d => d.PublishedAt)
                            .GreaterThanOrEquals(gte)
                            .LessThan(lt!)));

                    if (filters.Count > 0)
                        b.Filter(filters.ToArray());

                    return b;
                }))
            .From((query.Page - 1) * query.PageSize)
            // No text query → every hit scores identically, so order by recency instead:
            // the home page then shows the latest articles, not an arbitrary slice of the
            // index. Keyword searches keep score order (relevance first).
            .Sort(so =>
            {
                if (string.IsNullOrWhiteSpace(query.Query))
                    so = so.Descending(f => f.PublishedAt);
                return so;
            })
            .Aggregations(a =>
            {
                a.Terms("fac_companies", t => t.Field(f => f.Metadata.Companies.Suffix("keyword")).Size(50));
                a.Terms("fac_persons", t => t.Field(f => f.Metadata.Persons.Suffix("keyword")).Size(50));
                a.Terms("fac_countries", t => t.Field(f => f.Metadata.Countries.Suffix("keyword")).Size(50));
                a.Terms("fac_cities", t => t.Field(f => f.Metadata.Cities.Suffix("keyword")).Size(50));
                a.Terms("fac_events", t => t.Field(f => f.Metadata.Events.Suffix("keyword")).Size(50));
                a.Terms("fac_tags", t => t.Field(f => f.Metadata.Tags.Suffix("keyword")).Size(50));

                // Date drilldown facets — all top-level. Order is produced by the aggregation
                // (fac_years key desc; fac_months/fac_days key asc) and preserved by the
                // extractor. fac_months/fac_days are emitted only when their parent level(s) are
                // selected, so an unscoped search never computes a year-/month-wide histogram.
                // OpenSearch.Client 1.8.0 exposes no `size` on date_histogram, so the 10/12/31
                // caps from the spec are enforced in ExtractDateKeys (a Take) instead.
                a.DateHistogram("fac_years", dh => dh
                    .Field(f => f.PublishedAt)
                    .CalendarInterval(DateInterval.Year)
                    .Order(HistogramOrder.KeyDescending));
                if (query.Year is not null)
                    a.DateHistogram("fac_months", dh => dh
                        .Field(f => f.PublishedAt)
                        .CalendarInterval(DateInterval.Month)
                        .Order(HistogramOrder.KeyAscending));
                if (query.Year is not null && query.Month is not null)
                    a.DateHistogram("fac_days", dh => dh
                        .Field(f => f.PublishedAt)
                        .CalendarInterval(DateInterval.Day)
                        .Order(HistogramOrder.KeyAscending));
                return a;
            })
            );

        var hits = searchResponse.Documents.ToList();
        var total = (int)searchResponse.Total;

        var facets = new SearchFacets(
            ExtractTermsKeys(searchResponse, "fac_companies"),
            ExtractTermsKeys(searchResponse, "fac_persons"),
            ExtractTermsKeys(searchResponse, "fac_countries"),
            ExtractTermsKeys(searchResponse, "fac_cities"),
            ExtractTermsKeys(searchResponse, "fac_events"),
            ExtractTermsKeys(searchResponse, "fac_tags"),
            ExtractDateKeys(searchResponse, "fac_years", DateUnit.Year, 10),
            ExtractDateKeys(searchResponse, "fac_months", DateUnit.Month, 12),
            ExtractDateKeys(searchResponse, "fac_days", DateUnit.Day, 31));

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

    /// <summary>
    /// Keeps an extracted event date only when it is a complete <c>yyyy-MM-dd</c> date.
    ///
    /// The extractor answers with partial dates sometimes ("2023-10-??", "2027-01", "2026-??-20").
    /// OpenSearch maps this field as <c>date</c> and rejects anything that is not a complete date,
    /// which fails the WHOLE document — so one garbled date used to make an article unindexable.
    /// An incomplete value is therefore dropped rather than sent.
    ///
    /// Only the exact form the extractor is asked for counts. A value that merely parses is not
    /// promoted: filling in a day the model never gave would be inventing data.
    /// </summary>
    internal static string? CompleteDate(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _)
            ? value
            : null;

    private static string[] ExtractTermsKeys(ISearchResponse<SearchDocument> response, string key)
    {
        var terms = response.Aggregations.Terms(key);
        return terms?.Buckets?
            .Select(b => b.Key?.ToString() ?? "")
            .Where(k => !string.IsNullOrEmpty(k))
            .ToArray() ?? [];
    }

    // A date_histogram bucket key is a bucketed epoch (ms, UTC). Map to the wanted calendar
    // field, preserving the bucket order the aggregation produced, then cap to `max` (the
    // 10/12/31 spec sizes — OpenSearch.Client 1.8.0 has no `size` on date_histogram). An
    // absent facet (parent level not selected → not emitted) yields an empty array.
    private static int[] ExtractDateKeys(
        ISearchResponse<SearchDocument> response, string key, DateUnit unit, int max)
    {
        var buckets = response.Aggregations.DateHistogram(key)?.Buckets;
        if (buckets is null || !buckets.Any())
            return [];
        // A `calendar_interval` date_histogram emits EVERY calendar unit between the min and max
        // of the filtered docs, including EMPTY ones (doc_count 0 — June with one doc yields all
        // 30 day buckets). Keep only the buckets that actually hold documents.
        // A bucket key is a bucketed epoch (ms UTC); cast to long for the pure extractor —
        // exact for any real timestamp.
        var values = DateDrilldown.ExtractDateField(buckets.Where(b => b.DocCount > 0).Select(b => (long)b.Key), unit);
        return values.Length > max ? values.Take(max).ToArray() : values;
    }

    // The naive timestamp read back from OpenSearch/Postgres is a UTC number (the containers run
    // on a UTC clock). STJ serialises an Unspecified DateTime with no marker, so the browser
    // re-reads it as client-local time — that is why a fresh article showed "1 hour ago" on a
    // UTC+1 client. Relabel to Utc (SpecifyKind does not shift the number) so the JSON carries a Z.
    internal static Article MapToArticle(SearchDocument doc)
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
            PublishedAt: doc.PublishedAt is { } published
                ? DateTime.SpecifyKind(published, DateTimeKind.Utc)
                : null,
            CollectedAt: DateTime.SpecifyKind(doc.CollectedAt, DateTimeKind.Utc),
            Status: doc.Status ?? "",
            Metadata: metadata,
            CreatedAt: DateTime.SpecifyKind(doc.CreatedAt, DateTimeKind.Utc),
            UpdatedAt: DateTime.SpecifyKind(doc.UpdatedAt ?? DateTime.UtcNow, DateTimeKind.Utc));
    }
}
