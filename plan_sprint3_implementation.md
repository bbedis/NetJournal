# Sprint 3 – Indexer & Search API Implementation Plan

## Goal
Consume `annotator.done` messages, index enriched articles into OpenSearch, expose REST search API.

## Files to create/modify

### New files

#### 1. `src/backend/NetJournal.Search/NetJournal.Search.csproj`
- Worker SDK (hosting BackgroundService) + ASP.NET Core (HTTP endpoints)
- Packages: Microsoft.Extensions.Hosting (wildcard), OpenSearch.Net + OpenSearchClient (wildcard), RabbitMQ.Client (6.8.1), Serilog.AspNetCore (wildcard)
- ProjectReference: NetJournal.Shared

#### 2. `src/backend/NetJournal.Search/Program.cs`
- Generic Host builder + WebHost for HTTP
- DI: IOpenSearchClient (singleton, connects to ES_URL), IRabbitMqPublisher (uses Collector's RabbitMqPublisher), IndexerConsumer, IQueryHandler<SearchQuery, SearchResult>, IQueryHandler<GetArticleByIdQuery, Article?>, IQueryHandler<GetAllArticlesQuery, IEnumerable<Article>>, SearchQueryValidator
- HostedService: IndexerWorker
- Exception handler middleware
- Endpoints: GET /, GET /api/articles (paginated search), GET /api/articles/{id:guid}, POST /api/articles/search (full search with facets)
- Serilog console + file logging

#### 3. `src/backend/NetJournal.Search/appsettings.json`
- ConnectionStrings: Postgres (not used here, for reference), RabbitMQ (same as annotator), OpenSearch (http://localhost:9200)
- OpenSearch: IndexName=netjournal-articles
- Search: DefaultPageSize=20, MaxResults=1000

#### 4. `src/backend/NetJournal.Search/appsettings.Development.json`
- Same structure, localhost defaults

#### 5. `src/backend/NetJournal.Search/Infrastructure/OpenSearch/ISearchRepository.cs`
```csharp
public interface ISearchRepository
{
    Task IndexAsync(Article article, CancellationToken ct = default);
    Task<Article?> GetByIdAsync(string id, CancellationToken ct = default);
    Task<SearchResult> SearchAsync(ArticleSearchQuery query, CancellationToken ct = default);
}
```

#### 6. `src/backend/NetJournal.Search/Infrastructure/OpenSearch/SearchRepository.cs`
- Uses OpenSearchClient
- IndexAsync: serializes Article to JSON, calls IndexAsync on index name from config
- GetByIdAsync: GetAsync
- SearchAsync: matches_all base + optional filters on companies/persons/countries/cities/events/tags/title/content fields. Uses Match queries for text, Term queries for keyword fields. Aggregations for facets (companies, persons, countries, cities, events, tags)

#### 7. `src/backend/NetJournal.Search/Application/SearchQuery.cs`
```csharp
public record ArticleSearchQuery(
    string? Query,           // full-text search on title/content
    string[]? Companies,     // filter by companies
    string[]? Persons,       // filter by persons
    string[]? Countries,     // filter by countries
    string[]? Cities,        // filter by cities
    string[]? Events,        // filter by events
    string[]? Tags,          // filter by tags
    string? FromDate,        // filter by date range start
    string? ToDate,          // filter by date range end
    int Page = 1,
    int PageSize = 20) : IQuery<SearchResult>;

public record SearchResult(IEnumerable<Article> Hits, int Total, SearchFacets Facets);
public record SearchFacets(
    string[] Companies, string[] Persons, string[] Countries,
    string[] Cities, string[] Events, string[] Tags);

public record GetArticleByIdQuery(Guid Id) : IQuery<Article?>;
public record GetAllArticlesQuery(int Page = 1, int PageSize = 20) : IQuery<PaginatedResult<Article>>;
public record PaginatedResult<T>(IEnumerable<T> Items, int Total, int Page, int PageSize);
```

#### 8. `src/backend/NetJournal.Search/Application/SearchQueryHandlers.cs`
- SearchQueryHandler: delegates to ISearchRepository.SearchAsync
- GetArticleByIdQueryHandler: delegates to ISearchRepository.GetByIdAsync
- GetAllArticlesQueryHandler: delegates to ISearchRepository.SearchAsync with matches_all

#### 9. `src/backend/NetJournal.Search/Infrastructure/Messaging/IndexerConsumer.cs`
- Subscribes to `annotator.done` routing key on topic exchange
- Deserializes AnnotatorDoneMessage, calls ISearchRepository.IndexAsync
- Pattern: identical to AnnotateConsumer (same RabbitMQ pattern)
- Auto-declares queue `searcher.indexer`, binds to `annotator.done`

#### 10. `src/backend/NetJournal.Search/Worker/IndexerWorker.cs`
- BackgroundService wrapping IndexerConsumer.StartAsync
- Same pattern as AnnotateWorker

#### 11. `src/backend/NetJournal.Search/Validators/SearchQueryValidator.cs`
- Validates Page >= 1, PageSize >= 1 && <= 1000

### Modified files

#### 12. `docker-compose.dev.yml`
- Add OpenSearch service (opensearchproject/opensearch:2) on port 9200
- Add OpenSearch Dashboards service on port 5601 (NOT Kibana — incompatible with OpenSearch)
- Add environment vars: discovery.type=single-node,DISABLE_INSTALL_DEMO_CONFIG=true,DISABLE_SECURITY_PLUGIN=true (for dev)

#### 13. `src/backend/NetJournal.Shared/Infrastructure/Topology.cs`
- Add: `public const string IndexerReady = "searcher.indexer";` (or reuse AnnotatorDone — the indexer binds to annotator.done queue, so this isn't a new routing key)
- Actually, no topology change needed — the indexer just binds its own queue to `annotator.done` routing key, same as annotator does. It's a fan-out pattern.

#### 14. `src/backend/NetJournal.sln`
- Add NetJournal.Search project

### Tests

#### 15. `src/backend/NetJournal.Search.Unit.Tests/`
- `SearchQueryHandlerTests.cs` — mock ISearchRepository, verify SearchAsync called with correct query params
- `SearchQueryHandlerTests.cs` — query with no filters returns all hits
- `SearchQueryValidatorTests.cs` — invalid Page/PageSize rejected

#### 16. `src/backend/NetJournal.Search.Integration.Tests/`
- `IndexerIntegrationTests.cs` — testcontainers for OpenSearch + RabbitMQ. Index article, verify it appears in search results

---

## Implementation Order
1. Update Topology (add IndexerReady constant)
2. Create NetJournal.Search project files (csproj, Program.cs, appsettings)
3. Create domain/models (SearchQuery.cs)
4. Create ISearchRepository + SearchRepository
5. Create handlers
6. Create IndexerConsumer + IndexerWorker
7. Update docker-compose.dev.yml
8. Create test projects + tests
9. Update NetJournal.sln
10. Verify: build + tests

---

## Progress Status (updated 2026-06-04)

### DONE

| # | Item | Status | Notes |
|---|------|--------|-------|
| 1 | NetJournal.Search.csproj | DONE | Packages: OpenSearch.Client 1.8.0, RabbitMQ.Client 7.2.1, Serilog.AspNetCore, FluentValidation, FluentValidation.DependencyInjectionExtensions |
| 2 | Program.cs | DONE | WebApp with Serilog, DI, endpoints (GET /, GET /api/articles, GET /api/articles/{id:guid}, POST /api/articles/search) |
| 3 | appsettings.json + Development | DONE | OpenSearch, RabbitMQ, Search config |
| 4 | SearchQuery.cs | DONE | ArticleSearchQuery, SearchResult, SearchFacets, GetArticleByIdQuery, GetAllArticlesQuery, PaginatedResult<T> |
| 5 | SearchQueryHandlers.cs | DONE | SearchQueryHandler, GetArticleByIdQueryHandler, GetAllArticlesQueryHandler |
| 6 | ISearchRepository + SearchRepository | DONE | IndexAsync, GetByIdAsync, SearchAsync with facets/aggregations. Includes SearchDocument POCOs |
| 7 | IndexerConsumer.cs | DONE | Subscribes to `annotator.done`, fetches article from Postgres via `IArticleRepository`, indexes to OpenSearch |
| 8 | IndexerWorker.cs | DONE | BackgroundService wrapping IndexerConsumer |
| 9 | SearchQueryValidator.cs | DONE | Page > 0, PageSize 1-1000 |
| 10 | Topology.cs | DONE | Already has `AnnotatorDone` constant — no change needed |
| 11 | NetJournal.sln | DONE | Search project entry already present with proper config |

### DONE (updated 2026-06-05)

| # | Item | Status | Notes |
|---|------|--------|-------|
| 12 | docker-compose.dev.yml | DONE | Added OpenSearch + OpenSearch Dashboards (port 9200 + 5601) |
| 13 | Search.Unit.Tests | DONE | 3 test files: SearchQueryHandlerTests, GetAllArticlesQueryHandlerTests, SearchQueryValidatorTests |
| 14 | Search.Integration.Tests | DONE | testcontainers: Postgres + RabbitMQ + OpenSearch. 3 tests: publish-to-exchange, unroutable message, search with facets |
| 15 | Fix SearchRepository DI | DONE | Factory lambda with in-memory config for OpenSearch URL + index name |
| 16 | Fix Search project dependency | DONE | PostgresArticleRepository + RabbitMqPublisher already in Shared |
| 17 | Cleanup csproj | DONE | All packages correct, build passes clean |

### DONE (updated 2026-06-06)

| # | Item | Status | Notes |
|---|------|--------|-------|
| 18 | IMessageBus interface updated | DONE | New signature: PublishAsync(exchangeName, routingKey, message), SubscribeAsync(queueName, exchangeName, routingKey, onMessage, useRetryPattern) |
| 19 | RabbitMqBus.cs | DONE | Already implements new IMessageBus signatures — no code changes needed |
| 20 | Fix all callers for IMessageBus | DONE | Collector CollectArticlesHandler, Annotator AnnotateHandler + AnnotateConsumer, Search Program.cs — removed ConnectAsync, updated method signatures |
| 21 | IndexerConsumer.cs | DONE | Added `using NetJournal.Shared.Infrastructure.Repositories;` for IArticleRepository |
| 22 | CLAUDE.md — external lib rule | DONE | Added rule: all third-party libs must be wrapped behind interface in NetJournal.Shared |
| 23 | **BUILD STATUS** | **CLEAN** | **0 errors, 0 warnings across entire solution** |
