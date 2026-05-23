# Sprint 3 – Indexer & Search API

## Goal
Consume `annotator.done` messages, index enriched articles into OpenSearch, expose a REST search API.

## 1. Architecture
- **Indexer Service:** `IndexerWorker` consumes messages and calls `OpenSearchClient.IndexAsync`.
- **API:** ASP.NET Core controller `ArticleSearchController` using `OpenSearchClient`.

## 2. Indexer Example
````csharp
public class IndexerWorker : BackgroundService
{
    private readonly IRabbitMqSubscriber _subscriber;
    private readonly IOpenSearchClient _client;

    public IndexerWorker(IRabbitMqSubscriber sub, IOpenSearchClient client) { _subscriber = sub; _client = client; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await _subscriber.SubscribeAsync("annotator.done", async msg =>
        {
            var article = JsonSerializer.Deserialize<Article>(msg);
            await _client.IndexAsync(article, ct);
        }, ct);
    }
}
````

## 3. Search API
````csharp
[ApiController]
[Route("/api/articles/search")]
public class ArticleSearchController : ControllerBase
{
    private readonly IOpenSearchClient _client;
    public ArticleSearchController(IOpenSearchClient client) => _client = client;

    [HttpPost]
    public async Task<ActionResult<SearchResponse>> Search([FromBody] SearchQuery query, CancellationToken ct)
    {
        var result = await _client.SearchAsync(query, ct);
        return Ok(result);
    }
}
````

## 4. OpenSearch Mapping
````json
{
  "mappings": {
    "properties": {
      "companies": {"type": "keyword"},
      "persons": {"type": "keyword"},
      "countries": {"type": "keyword"},
      "cities": {"type": "keyword"},
      "events": {"type": "text"},
      "event_date": {"type": "date"},
      "tags": {"type": "keyword"},
      "title": {"type": "text"},
      "content": {"type": "text"}
    }
  }
}
````

## 5. Testing
- Unit tests for `SearchQuery` parsing.
- Integration test: publish `annotator.done`, search endpoint returns expected results.

---

**Verification:**
- Indexer indexes a sample article.
- Search API returns correct facets.
