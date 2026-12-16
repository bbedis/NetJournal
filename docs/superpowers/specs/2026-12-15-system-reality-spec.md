# NetJournal — System Reality Spec (SDD source of truth)

Date: 2026-12-15 · Status: **ACTIVE — derived from static analysis of the code on this date**

**Provenance**: written by reverse-engineering the implementation, not from memory.
Spot-verified against source (queue names, endpoints, config keys, scraper heuristic).
NOT verified at runtime — no service was started, no test suite executed for this document.
Where this spec and the code disagree, the code wins and this file must be corrected in the same commit.

---

## 1. SDD workflow (how this file is used)

Spec-Driven Development loop for every feature or behavior change:

1. **Spec** — update the relevant section below (or add a dated feature spec in this
   folder that amends it) BEFORE writing code. A spec change is a commit-able artifact.
2. **Plan** — dated `*-plan.md` in this folder, listing files to touch and tests to write.
3. **Code + tests** — implement per plan; TDD where practical (xUnit, Bogus/NSubstitute/
   FluentAssertions; In-Memory only in tests).
4. **Sync** — if reality diverged from the approved spec during implementation, update
   this file in the same PR and note the divergence.

Rules that are invariant across all specs (from CLAUDE.md, enforced here as spec invariants):

- **I1** Third-party libraries are confined to wrappers: Postgres → `IArticleRepository` /
  `ISourceCacheRepository`; OpenSearch → `ISearchRepository`; messaging → MassTransit
  `IPublishEndpoint` / `IConsumer<T>`. No `Npgsql` / `OpenSearch.Client` / `RabbitMQ.Client`
  `using` in handlers, workers, or business code.
- **I2** No MediatR. CQRS via the house `IDispatcher` (Shared). Commands/queries are never
  exposed as endpoint parameters.
- **I3** Every service has `<Service>.Unit.Tests` (TDD+BDD) and, where it has integration
  surface, `<Service>.Integration.Tests`.
- **I4** NuGet packages: latest, declared via `dotnet add package`, never `Version="*"`.
- **I5** New behavior ships with its test in the same change (ponytail rule: lazy code
  without its check is unfinished).

---

## 2. System overview

Four .NET 10 projects + one Angular 21 app. Data flow:

```
RSS feeds (~49, all type=rss)
      │  Collector (BackgroundService loop, parallel per source)
      ▼
PostgreSQL  articles (+ source_cache)  ──publish──▶  RabbitMQ
      │                                                │
      │                                   queue "annotator" (limit 1)
      ▼                                                ▼
Search API ◀──index── OpenSearch ◀──AnnotatorDoneMessage── Annotator (LLM enrich)
      ▲
      │  HTTP (Angular app: POST /api/articles/search, GET /api/articles/{id})
Angular 21 SPA (search page + article detail)
```

Kubernetes orchestration (`k8s/`): **all four workloads are Deployments** — collector
included: `22-collector.yaml` runs `CollectWorker`'s in-code infinite loop ("Deployment
unique, pas de CronJob", comment in that file). No K8s CronJob exists today. Dev via
`docker-compose.*.yml`; schema from `docker/init-db.sql` (mirrored in `k8s/10-postgres.yaml`).
No EF migrations. CI/CD: `azure-pipelines.yml` Test→Build(4 GHCR images)→Deploy(secret
gate + sed tag pin + kubectl apply).

---

## 3. Contracts (as implemented)

### 3.1 HTTP API — NetJournal.Search only (Web SDK)

| Route | Method | Request | Response |
|---|---|---|---|
| `/` | GET | — | plain text `NetJournal Search API v1 - Running` |
| `/api/articles` | GET | query-string `GetArticlesRequest`: Query?, Companies[]/Persons[]/Countries[]/Cities[]/Events[]/Tags[], Year?/Month?/Day?, Page=1, PageSize=20 | `{ items: Article[], total, page, pageSize }` |
| `/api/articles/{id:guid}` | GET | — | Article JSON, or 404 `{ message: "Article non trouvé." }` (hardcoded FR) |
| `/api/articles/search` | POST | body `ArticleSearchRequest` (same fields as above) | `{ hits: Article[], total, facets: SearchFacets }` — facets = 6 `string[]` keys + `Years`/`Months`/`Days` `int[]` |

- Validation: `ValidationFilter<T>` (FluentValidation) on both search routes.
- Auth: `X-API-Key` header, fixed-time compare, enforced on `/api/*` **only when**
  `Authentication:ApiKey` is set; required config outside Development.
- CORS from `Cors:AllowedOrigins`. Swagger (Swashbuckle) dev-only; it exists mainly to
  make minimal-API startup boot (`Program.cs:98-108`).
- All search handlers delegate to `ISearchRepository` → OpenSearch. Postgres is read only
  for the by-id route and for `IndexerConsumer` reloads.

### 3.2 Messaging (MassTransit 8.3.6, RabbitMQ; default topic exchange per message type)

| Contract | Publisher | Consumer | Queue |
|---|---|---|---|
| `BusReadyProbe` (Collector-internal) | Collector `CollectWorker` liveness probe | Collector `BusReadyConsumer` | convention |
| `ArticleCollected(Guid ArticleId)` | Collector `CollectArticlesHandler`; Annotator `RetryAnnotateWorker` | Annotator `AnnotateConsumer` | **"annotator"**, `ConcurrentMessageLimit = 1` |
| `AnnotatorDoneMessage(Guid ArticleId, EntityMetadata Metadata)` | Annotator `AnnotateHandler` (success only) | Search `IndexerConsumer` | convention (consumer class name) |

### 3.3 Data model

- `Article` (record): `Id, Title, Content, Url, SourceName, SourceType, PublishedAt?, CollectedAt, Status, Metadata (JsonDocument), CreatedAt, UpdatedAt`; computed `UrlHash` = SHA256(Url). Factory `Article.New` defaults status `"pending_annotation"`, metadata `{}`.
- Statuses in use: `pending_annotation` → `annotated` | `failed` | `skipped`.
- `SourceCacheEntry` (record): `SourceUrl, ETag?, LastModified?, NextAttemptAtUtc?`.
- `EntityMetadata`: `Companies/Persons/Countries/Cities/Events/Tags` (`string[]`, default `[]`), `EventDate?`, `Empty` singleton.
- SQL (`docker/init-db.sql`): `articles` (url UNIQUE, url_hash TEXT UNIQUE, metadata JSONB, GIN index; naive `TIMESTAMP` columns) + `source_cache` (TIMESTAMPTZ columns, `ON CONFLICT DO UPDATE`). No migrations tool.
- OpenSearch: no index template/mapping in repo — index created implicitly on first write; facet queries rely on `.keyword` dynamic-mapping subfields (`netjournal-articles` default index name).

### 3.4 Config keys (code-read names)

- Collector: `ConnectionStrings:Postgres|RabbitMQ`, `Collector:Sources[]`, `Collector:PollingIntervalHours|PollingIntervalMinutes`, `Collector:MaxArticlesPerCycle` (**per source**, not per cycle), `Collector:MaxParallelSources` (default 2), `Collector:UserAgent`.
- Annotator: `ConnectionStrings:*`, `Llm:Endpoint` (default `http://localhost:1234/v1`), `Llm:Model` (`gpt-oss-20b`), `Llm:ApiKey` (`none`), `Llm:MaxAttempts` (3), `Llm:RetryDelayMs` (1500), `Retry:IntervalMinutes` (5), `Retry:StaleMinutes` (15), `Retry:BatchSize` (50).
- Search: `ConnectionStrings:Postgres|RabbitMQ|OpenSearch`, `OpenSearch:IndexName`, `Cors:AllowedOrigins`, `Authentication:ApiKey`.

---

## 4. Per-service behavior spec

### 4.1 Collector (Worker SDK, no HTTP)

- `CollectWorker` waits for a RabbitMQ round-trip (250 ms poll, 60 s fail-open), then loops:
  `CollectArticlesCommand` → sleep `PollingIntervalMinutes` (>0) else `PollingIntervalHours` (default 6 h). **Not** a K8s cron in code — the loop is in-process.
- Each cycle: `Parallel.ForEachAsync` over all `ISourceReader`s, degree `MaxParallelSources`.
  Per source: conditional fetch (`If-None-Match`/`If-Modified-Since`, 304 → skip) →
  `InsertUniqueAsync` (`ON CONFLICT (url_hash) DO NOTHING`) → publish `ArticleCollected`
  per genuinely new article → upsert `source_cache`. Per-source try/catch isolation: one
  429/slow/DB failure never blocks another source or the cycle.
- 429 handling: server `Retry-After` persisted as `source_cache.next_attempt_at`; source is
  skipped (not delayed in-cycle) until that time. No fixed cap on Retry-After.
- Readers by `SourceConfig.Type`: `rss` (CodeHollow.FeedReader), `api` (generic JSON:
  `articles|data|root`, `url|link`, `published_at|publishedDate`), `scraper`
  (HtmlAgilityPack anchors). All share `ConditionalFetcher` (5 MiB guard, honest UA,
  Polly: 5 retries exponential 2 s, 30 s timeout, per-source rate limit).
- Sources: **49 RSS feeds**, configured in `appsettings.Development.json` (dev) and mirrored
  as `COLLECTOR__SOURCES__N__*` env in `k8s/01-configmap.yaml` (prod). No `api`/`scraper`
  source is configured anywhere — those code paths run zero instances today.

### 4.2 Annotator (Worker SDK, no HTTP)

- `AnnotateConsumer` (`IConsumer<ArticleCollected>`, queue "annotator", concurrency 1) →
  dispatcher `AnnotateCommand(id)`.
- `AnnotateHandler`: load article; empty content → fetch+clean body via
  `HtmlArticleBodyFetcher` (30 s timeout); empty body → status `skipped`; fetch/LLM
  exception → `failed`; success → persist metadata, status `annotated`, publish
  `AnnotatorDoneMessage` (**only on success**).
- LLM: OpenAI SDK against an OpenAI-compatible endpoint; French system prompt; **text mode**
  (no `response_format` — gpt-oss-20b rejects `json_object`); first JSON object extracted
  from free text; retry on empty/truncated output (`Llm:MaxAttempts`, `Llm:RetryDelayMs`).
- `RetryAnnotateWorker`: every 5 min, re-publishes `ArticleCollected` for rows in
  `pending_annotation`/`failed` older than 15 min, batch 50. **No retry cap** (documented
  `shortcut:` in code).

### 4.3 Search (Web SDK — the only HTTP service)

- See §3.1. `IndexerConsumer` on `AnnotatorDoneMessage`: reload article from Postgres →
  `searchRepository.IndexAsync`. Facet casing: DB/LLM side PascalCase vs lowercase reader was
  a past bug class — index-side field naming must stay consistent (see memory
  `index-facets-casing-fix`).

### 4.4 Frontend — netjournal-app (Angular 21)

- Routes (all eager): `''` → redirect `search`; `search` → `SearchComponent`;
  `article/:id` → `ArticleDetailComponent`; `**` → redirect `search`.
- `ArticleService`: `POST {apiBaseUrl}/api/articles/search` (body `ArticleSearchQuery`),
  `GET {apiBaseUrl}/api/articles/{id}`. `apiBaseUrl`: dev `http://localhost:5000`
  (no proxy — CORS must be handled by backend), prod `''` (same-origin).
- `SearchStateService`: 14 signals (query, 6 facet arrays, year/month/day with cascade
  clearing, page/pageSize=20, results, loading flags). `toSearchQuery()` omits empty facets.
- `SearchComponent`: 300 ms debounced `valueChanges` search; facet effect (re-run only when
  any facet non-empty); date effect keyed `year|month|day` (skips first run); "Clear all"
  when any facet/date active.
- `ArticleDetailComponent`: reads `:id` from snapshot; missing id or fetch error → redirect
  `/search`; metadata chips Companies/Persons/Countries/Cities/Events/Tags; external link
  `rel="noopener noreferrer"`.
- `errorInterceptor`: flattens `HttpErrorResponse` → ProblemDetails `detail`→`title` →
  string body → browser Error → default message; rethrows **plain `Error(message)`**
  (status/ProblemDetails discarded — components never show backend messages).
- Shared components inject `SearchStateService` directly (date-drilldown, search-filters —
  no inputs/outputs); `article-card` takes `article`/`selected`, emits `select`.
- Tests: **Vitest 4.1** via `@angular/build:unit-test` (jsdom, 9 spec files); **Cypress 16**
  e2e (search, article-detail) — note: `cypress run` currently blocked at webpack
  preprocessor (Cypress 16 + Node 22, `node:` scheme); Vitest runs fine. Playwright deps
  installed but unused.

---

## 5. Known gaps & deviations (reality audit, 2026-12-15)

Tracked here so specs don't accidentally enshrine them as intended behavior. Each is a
candidate for a future feature spec — none is fixed by this document.

1. **Two hand-mirrored copies of the 49-source RSS list** (dev `appsettings.Development.json`
   vs prod `k8s/01-configmap.yaml`) — drift risk; not diffed line-by-line here.
2. **Scraper year heuristic hardcoded** `/2025`/`/2026` (`Scraper.cs:90`) — silently stops
   matching in 2027. `api`/`scraper` readers configured zero times.
3. **No OpenSearch index template/mapping in repo** — facets depend on dynamic `.keyword`
   subfields.
4. **No migrations tool** — single `docker/init-db.sql` + k8s copy; volumes don't re-run it.
5. **Naive `TIMESTAMP` vs `TIMESTAMPTZ`** mismatch: `articles` columns are naive but Npgsql
   writes timestamptz semantics; `source_cache` is TIMESTAMPTZ.
6. **Dead config keys**: `Search:DefaultPageSize`, `Search:MaxResults` (read nowhere);
   `Retry:*` and `Llm:MaxAttempts|RetryDelayMs` read but absent from all appsettings
   (code defaults only).
7. **Annotator dev LLM default inconsistent**: dev appsettings points at
   `http://localhost:11434/v1` / `llama3-fast`, while code default + prod is LM Studio
   `gpt-oss-20b`.
8. **Dead wiring**: Annotator registers ProblemDetails/exception handler though it exposes
   no endpoints; frontend `SkeletonLoaderComponent` never imported; `ArticleCard.view`
   output never emitted/bound; `SearchStateService.isSearching`/`setPageSize` uncalled.
9. **Typo in shared API**: `CustomExeptionHandler` class name (used by Annotator + Search).
10. **`SourceCacheRepository` static ctor** flips global `Dapper.DefaultTypeMap.MatchNamesWithUnderscores`
    — global side effect on all Dapper mappings.
11. **No retry cap** in `RetryAnnotateWorker` (self-documented shortcut).
12. **Frontend**: two overlapping search pipelines (subscription vs effect-driven
    `runSearch()`); the effect-driven subscription is not tracked on destroy. Invalid ARIA
    role `article-card` on card root. No CORS proxy in dev.
13. **404 message hardcoded French** `"Article non trouvé."` in the API.
14. **Cycle total unbounded**: `MaxArticlesPerCycle` is per-source; cross-source total =
    sources × cap (semantic change from the sequential era, documented in code).

---

## 6. Verification status

- **Spot-verified in source** (grep/read, 2026-12-15): queue `"annotator"` +
  `ConcurrentMessageLimit = 1` (`Annotator/Program.cs:66-69`); the three `/api` routes +
  `/` (`Search/Program.cs:152-195`); `Collector:Sources` absent from `appsettings.json`,
  present in `appsettings.Development.json:13`; scraper year XPath (`Scraper.cs:90`);
  `Llm:*` keys + defaults (`LlmClient.cs:26-28`).
- **Everything else**: single-pass static analysis by exploration agents; plausible and
  internally consistent, but not independently re-verified and not runtime-observed.
- **Not checked**: test-project internals, k8s/compose contents beyond env keys, CI
  (`azure-pipelines.yml`), `wiki/`, `graphify-out/`.