# NetJournal — System Reality Spec (SDD source of truth)

Date: 2026-12-15 · Amended: 2026-12-16 (adds NetJournal.Market) · Status: **ACTIVE**

**Provenance**: written by reverse-engineering the implementation, not from memory.
Spot-verified against source (queue names, endpoints, config keys, scraper heuristic).
The 2026-12-15 sections were NOT verified at runtime — no service was started, no test suite
executed for them. The **Market sections added 2026-12-16 were**: the dev stack was started,
a real collection pass ran against live providers, the test suite was executed, and the
provider coverage in §1.3 of the market design spec was confirmed by live calls.
Where this spec and the code disagree, the code wins and this file must be corrected in the same commit.

> Moved to the repository root on 2026-12-16 (was
> `docs/superpowers/specs/2026-12-15-system-reality-spec.md`) so it sits beside `CLAUDE.md`.
> Dated feature specs and plans stay under `docs/superpowers/specs/`.

---

## 1. SDD workflow (how this file is used)

Spec-Driven Development loop for every feature or behavior change:

1. **Spec** — update the relevant section below (or add a dated feature spec under
   `docs/superpowers/specs/` that amends it) BEFORE writing code. A spec change is a
   commit-able artifact.
2. **Plan** — dated `*-plan.md` under `docs/superpowers/specs/`, listing files to touch and
   tests to write.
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

Five .NET 10 projects + one Angular 21 app. Data flow:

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

Kubernetes orchestration (`k8s/`): **all four original workloads are Deployments** — collector
included: `22-collector.yaml` runs `CollectWorker`'s in-code infinite loop ("Deployment
unique, pas de CronJob", comment in that file). No K8s CronJob exists today. Dev via
`docker-compose.*.yml`; schema from `docker/init-db.sql` (mirrored in `k8s/10-postgres.yaml`).
No EF migrations. CI/CD: `azure-pipelines.yml` Test→Build(4 GHCR images)→Deploy(secret
gate + sed tag pin + kubectl apply).

**NetJournal.Market (added 2026-12-16)** is a fifth .NET project. It has **no k8s manifest and
no pipeline job** — `azure-pipelines.yml` contains no `market` reference, so nothing in CI builds
or deploys it. It **does** have an admin app as of 2026-12-17
(`src/frontend/netjournal-market-admin`, Angular 21). It is one image with three run modes
selected by `Market:RunMode`:

```
free market-data providers (8 verified, §1.3 of the market design spec)
      │  MarketCollectWorker — run mode `collect`, one pass then exit
      ▼
PostgreSQL  market_provider / market_instrument / market_instrument_source /
            market_provider_usage / market_quote / market_collection_run
      │
      ├── MarketApiService  — run mode `api` (Web SDK, :5001 in dev)
      │        ▲ HTTP CRUD + runs + articles review
      │        └── market-admin (Angular 21) — src/frontend/netjournal-market-admin
      │
      └── MarketArticlesWorker — run mode `articles`: picks instruments that moved,
           builds a context from market_quote + NetJournal article headlines, asks the
           local LLM for a FR and an EN draft, stores them as `draft` for human review
```

**Market is part of the NetJournal product, not a separate stack (2026-12-20).** It shares the
main Postgres, broker and network. `docker-compose.dev.yml` and `docker-compose.e2e.full.yml`
each run all three run modes; the standalone `docker-compose.market.dev.yml` was deleted after
its services were merged (env entries diffed one-for-one, nothing dropped). The only market
compose file left is `docker-compose.market.e2e.yml` — the deterministic no-LLM/no-provider gate
driven by `scripts/run-e2e-market.sh`, kept separate on purpose because folding it into the full
simulation would drag live provider calls and an LLM into a gate that must pass on every run.

---

## 3. Contracts (as implemented)

### 3.1 HTTP API — NetJournal.Search and NetJournal.Market (both Web SDK)

**NetJournal.Search**

| Route | Method | Request | Response |
|---|---|---|---|
| `/` | GET | — | plain text `NetJournal Search API v1 - Running` |
| `/api/articles` | GET | query-string `GetArticlesRequest`: Query?, Companies[]/Persons[]/Countries[]/Cities[]/Events[]/Tags[], Year?/Month?/Day?, Page=1, PageSize=20 | `{ items: Article[], total, page, pageSize }` |
| `/api/articles/{id:guid}` | GET | — | Article JSON, or 404 `{ message: "Article non trouvé." }` (hardcoded FR) |
| `/api/articles/search` | POST | body `ArticleSearchRequest` (same fields as above) | `{ hits: Article[], total, facets: SearchFacets }` — facets = 6 `string[]` keys + `Years`/`Months`/`Days` `int[]` |

- Validation: `ValidationFilter<T>` (FluentValidation) on both search routes.
- Auth: `X-API-Key` header, fixed-time compare, enforced on `/api/*` **only when**
  `Authentication:ApiKey` is set; required config outside Development.
- CORS from `Cors:AllowedOrigins` — a JSON array in `appsettings.Development.json`
  (`localhost:4200`, `localhost:8080`) and `[]` in `appsettings.json`, so **prod registers no
  origins**; the frontend is same-origin there. Set by env var as
  `Cors__AllowedOrigins__0=...` — one key per origin (see §3.4). Swagger (Swashbuckle)
  dev-only; it exists mainly to make minimal-API startup boot (`Program.cs:98-108`).
- All search handlers delegate to `ISearchRepository` → OpenSearch. Postgres is read only
  for the by-id route and for `IndexerConsumer` reloads.

**NetJournal.Market** (added 2026-12-16 — read from `NetJournal.Market/Program.cs:127-237`)

| Route | Method | Request | Notes |
|---|---|---|---|
| `/` | GET | — | plain text `NetJournal Market API v1 - Running` |
| `/api/market/providers` | GET / POST | POST body `ProviderRequest` | list / create |
| `/api/market/providers/{id:guid}` | GET / PUT / DELETE | PUT body `ProviderRequest` | read / update / delete |
| `/api/market/instruments` | GET / POST | POST body `InstrumentRequest` | list / create |
| `/api/market/instruments/{id:guid}` | GET / PUT / DELETE | PUT body `InstrumentRequest` | read / update / delete |
| `/api/market/instruments/{id:guid}/test` | POST | — | one live fetch, returns a `MarketQuote`, persists nothing |
| `/api/market/instruments/{id:guid}/quotes` | GET | optional `from` / `to` (`DateOnly`) | quotes for the instrument, filtered in memory |
| `/api/market/runs` | GET | — | the 50 most recent `market_collection_run` rows |
| `/api/market/collect/trigger` | POST | — | runs one pass by dispatching `CollectMarketCommand(1)` |
| `/api/market/articles` | GET | — | all `market_article` rows (no status filter) |
| `/api/market/articles/{id:guid}/publish` | POST | — | status → `published`, `published_at = now` |
| `/api/market/articles/{id:guid}/reject` | POST | — | status → `rejected`, `published_at = null` |

- Same `X-API-Key` / CORS / Swagger / `ValidationFilter<T>` conventions as Search
  (`MarketProviderValidator` in `Validators/`).
- Dispatched via `IDispatcher`, no MediatR. Routes bind the HTTP DTOs from
  `Application/MarketRequests.cs` (`ProviderRequest`, `InstrumentRequest`) and build the
  command inside the route — the same shape as Search's `ArticleSearchRequest`
  (`Search/Program.cs:182-188`). **No command or query is ever an endpoint parameter**
  (invariant **I2**).
- `/test` resolves the provider through `IMarketProviderRepository` and calls the factory
  with `instrument.ProviderId` **only** — it does **not** walk the `market_instrument_source`
  chain, and it does **not** increment `market_provider_usage`. So a `/test` call is a real
  provider call that is invisible to the quota counter.
- `/collect/trigger` goes through `CollectMarketHandler`, which skips disabled and
  quota-exhausted providers; the request itself is never refused when quota is gone.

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

**Market tables (added 2026-12-16, 7 tables, all `TIMESTAMPTZ`, all in the same
`docker/init-db.sql` and mirrored in `k8s/10-postgres.yaml`):**

| Table | Key columns | Notes |
|---|---|---|
| `market_provider` | `name` UNIQUE, `base_url`, `auth_header`, `rate_per_min/day/month`, `enabled` | `auth_header` holds an **env-var name**, never a key value |
| `market_provider_usage` | PK `(provider_id, usage_date)`, `calls` | one row per provider per GMT day; incremented **before** each HTTP attempt so a 404/429/quota-rejected call is never invisible |
| `market_instrument` | `symbol`, `kind`, `continent`, `country`, `currency`, `provider_id`, `fetch_frequency`, `enabled`, `last_fetched_at`, `next_attempt_at` | `provider_id` is the single-source fallback when no chain rows exist |
| `market_instrument_source` | PK-ish `UNIQUE(instrument_id, position)`, `UNIQUE(instrument_id, provider_id)`, `provider_symbol` | the ordered fetch chain. `provider_symbol` is per-row because the same instrument is not spelled the same way everywhere (`GSPC.INDX` on EODHD vs `^GSPC` on Yahoo/FMP) |
| `market_quote` | `instrument_id`, `quote_date`, `open/high/low/close` (`close` NOT NULL), `volume`, `currency`, `provider` | |
| `market_collection_run` | `run_mode`, `started_at`, `finished_at`, `status`, `instruments_total`, `quotes_written`, `errors` JSONB | one row per pass |
| `market_article` | `topic_key`, `language`, `title`, `body`, `status` (default `draft`), `model`, `instruments` JSONB, `news_refs` JSONB, `published_at` | human review gate: only `published` leaves the system |

Quota accounting is in HTTP **attempts**, not quotes written — a fully failed run still
consumes the day. `market_provider_usage` exists precisely because the earlier counter
counted quotes and made a 100%-failed run look like a free day.

### 3.4 Config keys (code-read names)

- Collector: `ConnectionStrings:Postgres|RabbitMQ`, `Collector:Sources[]`, `Collector:PollingIntervalHours|PollingIntervalMinutes`, `Collector:MaxArticlesPerCycle` (**per source**, not per cycle), `Collector:MaxParallelSources` (default 2), `Collector:UserAgent`.
- Annotator: `ConnectionStrings:*`, `Llm:Endpoint` (default `http://localhost:1234/v1`), `Llm:Model` (`gpt-oss-20b`), `Llm:ApiKey` (`none`), `Llm:MaxAttempts` (3), `Llm:RetryDelayMs` (1500), `Retry:IntervalMinutes` (5), `Retry:StaleMinutes` (15), `Retry:BatchSize` (50).
- Search: `ConnectionStrings:Postgres|RabbitMQ|OpenSearch`, `OpenSearch:IndexName`, `Cors:AllowedOrigins`, `Authentication:ApiKey`.
- Market: `Market:RunMode` (`api` | `collect` | `articles` — read before any other DI so the
  three workloads share one image), `Market:PollingIntervalMinutes` (**collect only** —
  unset/0 → one pass then exit, the K8s CronJob contract; > 0 → repeat, for the dev compose
  stack. `MarketArticlesWorker` ignores it and always one-passes),
  `Market:MaxParallelFetches` (default 1 — one independent chain walk per instrument),
  `ConnectionStrings:Postgres` (falls back to a Development default, else
  throws), `Llm:Endpoint|Model|ApiKey` (same LM Studio defaults as Annotator),
  `Cors:AllowedOrigins`, `Authentication:ApiKey`.
- Market provider keys are **never** in config, appsettings or the database:
  `market_provider.auth_header` stores the env-var name (e.g. `EODHD_API_KEY`) and the
  factory resolves the value from the host environment. Locally the values live in a
  gitignored `.env` at the repo root.
- **Two env-var rules that bite silently** (both were wrong at some point, neither fails
  loudly):
  1. `Cors:AllowedOrigins` has **no `Market:` prefix** — the env var is
     `Cors__AllowedOrigins__0`, not `Market__Cors__AllowedOrigins`. A prefixed key lands on
     `Market:Cors:AllowedOrigins`, which nothing reads.
  2. A `string[]` bound from env vars needs **one key per element**. A bare
     `Cors__AllowedOrigins=<url>` yields an **empty** array, not a one-element one.
  Both are asserted by `NetJournal.Market.Unit.Tests/Infrastructure/CorsConfigurationTests`,
  which drives the real EnvironmentVariables provider (`AddInMemoryCollection` stores keys
  literally and would prove nothing).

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
  (HtmlAgilityPack anchors), `news` (added 2026-12-20, see below). All share
  `ConditionalFetcher` (5 MiB guard, honest UA, Polly: 5 retries exponential 2 s, 30 s timeout,
  per-source rate limit).
- **`news` readers (added 2026-12-20).** `NewsReaderBuilder` dispatches on `SourceConfig.Provider`
  to one of four verified providers — marketaux, finnhub, guardian, newsdata — and `NewsReader`
  holds a single JSON parse whose differences live in a `NewsShape` record (dotted paths to the
  article array, title, url, body candidates, source, date). Every field name was read off a LIVE
  response, not a docs page. Two researched providers are deliberately absent: **alphavantage**
  (`NEWS_SENTIMENT` answers "this is a premium endpoint" on a free key — nothing to parse) and
  **gdelt** (rate-limits this network before returning any article, so its field names could not
  be observed rather than being guessed). An unlisted provider throws.
  Two facts worth carrying: Guardian is the **only** one of the six that returns real article text
  on a free tier (`fields.body`, 3–4k chars — the others give a snippet), and NewsData's free
  `content` field is the literal string `ONLY AVAILABLE IN PAID PLANS`, which is therefore
  excluded from the body candidates so it can never be stored as an article body.
  **Credentials:** the config row stores the env-var NAME; `IConfiguration` resolves the value.
  The key is appended to the *request* URL only, never to `SourceConfig.Url` — that value is the
  `source_cache` Postgres key and is printed in every log line, so a key in it would persist the
  secret to the database. `ConditionalFetcher` takes an optional `requestUrl` for exactly this.
- Sources: **48 RSS feeds** in `appsettings.Development.json` (dev), all `type=rss`. The prod
  mirror `k8s/01-configmap.yaml` carries only **40** of them — the two lists have drifted
  (gap 1). **No `news`/`api`/`scraper` source is configured anywhere yet** — the `news` readers
  are registered in DI but nothing invokes them, so those code paths run zero instances today.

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

### 4.5 Market (one image, three run modes — added 2026-12-16)

- `Program.cs` branches on `Market:RunMode` **before** building DI: `collect` → host with
  `MarketCollectWorker`; `articles` → host with `MarketArticlesWorker`; `api` →
  `WebApplication`. Both workers call `IHostApplicationLifetime.StopApplication()` in a
  `finally` so the CronJob pod completes; a pass exception sets `Environment.ExitCode = 1`.
  `Market:PollingIntervalMinutes` is read by the collect worker and
  `Market:Articles:PollingIntervalMinutes` by the articles worker; both default to 0 = one pass
  then exit (the CronJob contract), and a positive value makes either one repeat on that
  interval. A compose stack that runs with `--abort-on-container-exit` must keep both positive,
  or the worker finishing tears the whole stack down.
- **collect** (`CollectMarketHandler`): resolves the `market_instrument_source` chain for
  every enabled instrument (falling back to the instrument's own `provider_id` when no chain
  rows exist), then `Parallel.ForEachAsync` walks each chain — skipping disabled and
  quota-exhausted providers with a recorded reason, counting the call in
  `market_provider_usage` **before** the request, `break`ing on the first success. A 429 sets
  a bounded in-run cooldown and moves to the next source; total failure writes one cooldown
  row, success writes the quote and schedules `next_attempt_at = +24 h`. Per-instrument
  try/catch: one bad instrument never blocks another.
- **articles** (`GenerateMarketArticlesHandler`): picks instruments that moved, builds a
  context from `market_quote` + NetJournal article headlines, asks the local LLM for a FR and
  an EN draft, stores them as `draft`. Reports `{Candidates, ArticlesWritten,
  UnverifiedFigures}` — unverified figures are counted and **not** silently published.
- **api**: see §3.1. No OpenSearch, no RabbitMQ — Market talks to Postgres only.
- Provider coverage and the free-tier limits are recorded in
  `docs/superpowers/specs/2026-12-15-market-intelligence-design.md` §1.3, verified by live
  calls, not by reading pricing pages alone.

---

## 5. Known gaps & deviations (reality audit, 2026-12-15; §5.1 added 2026-12-16)

Tracked here so specs don't accidentally enshrine them as intended behavior. Each is a
candidate for a future feature spec — none is fixed by this document. Numbering is
continuous across §5 and §5.1.

1. **Two hand-mirrored RSS lists.** Dev `appsettings.Development.json` carries **48** feeds;
   prod `k8s/01-configmap.yaml` now carries the same **48**, field for field (verified). The
   drift that existed until 2026-12-16 — prod was 8 feeds short — is fixed, but the *risk* is
   not: the two files are still maintained by hand and nothing diffs them. The dev compose
   stack deliberately sets no `Collector__Sources__*` override so appsettings stays the single
   source of truth there.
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

### 5.1 Market gaps (open as of 2026-12-16; item 15 partly closed 2026-12-20)

15. **No k8s manifest, no pipeline job** — still open. `NetJournal.Market` exists in
    `NetJournal.sln`, the compose stacks and `docker/init-db.sql`. `k8s/` and
    `azure-pipelines.yml` do not mention it. *(The third half of this gap — "no admin app" — is
    closed: `src/frontend/netjournal-market-admin` has existed since 2026-12-17. The compose
    fusion of 2026-12-20 moved its three services into the main NetJournal stacks; it did not
    touch k8s or the pipeline.)*
16. **EODHD index symbols unverified.** 8 of the 27 instruments have a chain whose first
    source has not been confirmed by a live call: `IXIC / DJI / FCHI / GDAXI / FTSE / N225 /
    HSI .INDX` plus `TTE.PA`, `SAP.XETRA`, `HSBA.LSE`, `RR.LSE`. Tracked as **T8.5 (Bloquant)**
    in the market plan; 8 EODHD calls will settle it. Until then the Yahoo fallback is what
    is actually serving those instruments.
17. **Crude oil (BZ.F / CL.F) has exactly one source** — Yahoo. Yahoo is unofficial, needs no
    key, and 429s unpredictably; there is no second provider for it. Accepted trade-off, not
    an oversight: EODHD's commodities endpoint would cost 10 of 20 daily calls.
18. **Seed assumes a fresh volume.** `market_instrument` is `UNIQUE (provider_id, symbol)`, so
    re-running `docker/seed-market.sql` against an existing volume fails or half-inserts. The
    seed file says so in its header.
19. **`market_provider_usage` has no retention or pruning** — one row per provider per day,
    growing forever.
20. **The EODHD 500-call welcome bonus is not accounted for.** Whether it lifts the 20/day cap
    is **unknown and was not guessed**; the code paces against `rate_per_day` from the seed.
21. **`/instruments/{id}/test` is an uncounted provider call.** It bypasses both the fallback
    chain and `market_provider_usage`, so manual testing silently spends free-tier quota.
22. **Dead null-check in the article routes**: `PublishArticleCommandHandler` /
    `RejectArticleCommandHandler` throw `NotFoundException` when the row is missing, so the
    `article is null ? Results.NotFound(...)` branch in `Program.cs` can never run.
23. **A missing provider key is not an error.** `MarketDataProviderFactory.ResolveKey` returns
    `string.Empty` when the env var is absent, so the provider is called with an empty
    `apikey=`, answers 401/403, and the chain walks on. On a cluster where no market keys are
    provisioned (the current state — `scripts/provision-k8s-secrets.sh` knows none of them),
    every keyed provider fails and only `frankfurter` + `yahoo` work, with the reason buried
    in per-instrument logs.
24. **`Market:RunMode` unset defaults to `api`.** A market workload deployed without the env
    var becomes an HTTP server instead of a worker, and the CronJob would serve traffic and
    never collect.
25. **The articles pass writes nothing until two days of quotes exist.** `BuildCandidate`
    returns null when there is no previous close, so a first collection day yields zero
    articles. Correct — a move needs a baseline — but surprising.
26. **The untraceable-figure count is discarded.** `CountUntraceableNumbers` runs after
    generation and its result reaches only a log line and the pass result; `market_article`
    has no column for it, so the review UI cannot see which drafts carry unverified figures.

### 5.2 Fixed during this audit (kept here so the reasoning is not lost)

- `k8s/10-postgres.yaml` was missing `market_provider_usage` and
  `market_instrument_source`, then `source_cache`. All 9 tables and every index are now
  byte-identical to `docker/init-db.sql` (verified by normalising and diffing both).
- `docker-compose.market.dev.yml` set `Market__Cors__AllowedOrigins=<url>` — wrong prefix
  *and* wrong array form, so CORS was empty. Now `Cors__AllowedOrigins__0`.
- `docker-compose.market.dev.yml` passed 5 provider keys while the seed enables 6 keyed
  providers; `FMP_API_KEY` was missing.

### 5.3 Fixed 2026-12-16, second pass (the four decisions taken after §5.2)

- **The 8 prod-missing RSS feeds** added to `k8s/01-configmap.yaml` as indices 40-47, field
  for field from dev (closes the drift in gap 1).
- **Market provider keys** are now prompted by `scripts/provision-k8s-secrets.sh`
  (`EODHD_API_KEY`, `TWELVEDATA_API_KEY`, `ALPHAVANTAGE_API_KEY`, `TIINGO_API_KEY`,
  `MARKETSTACK_API_KEY`, `FMP_API_KEY`) and documented in `k8s/SECRETS.md`. Blank is allowed
  but the script now **warns** which ones were left empty, because a blank key fails auth
  silently (gap 23).
- **Image versions pinned** to what k8s and the e2e stacks already run: dev compose
  `postgres:15`→`17`, `rabbitmq:3-management`→`3.13-management`, `opensearch:2`→`2.17.0`,
  `opensearch-dashboards:2`→`2.17.0`, `node:20-alpine`→`22-alpine`; and
  `Search.Integration.Tests` `postgres:15`→`17` — the lone suite testing a database no
  environment ran. Every tag was checked to exist via `docker manifest inspect`; that proves
  the tag exists, **not** that it is the newest upstream.
- **`docker-compose.dev.yml` rebuilt.** Broken beyond the two gaps reported: the `search`
  build context was `./src` while `Search.Dockerfile` COPYs `src/backend/...`, so the image
  could not build at all; the frontend mounted `./frontend/netjournal-app`, a path that does
  not exist. Both fixed, `init-db.sql` mounted, `collector` + `annotator` added.

---

## 6. Verification status

- **Spot-verified in source** (grep/read, 2026-12-15): queue `"annotator"` +
  `ConcurrentMessageLimit = 1` (`Annotator/Program.cs:66-69`); the three `/api` routes +
  `/` (`Search/Program.cs:152-195`); `Collector:Sources` absent from `appsettings.json`,
  present in `appsettings.Development.json:13`; scraper year XPath (`Scraper.cs:90`);
  `Llm:*` keys + defaults (`LlmClient.cs:26-28`).
- **Runtime-verified 2026-12-16 (Market only)**: the dev stack was started on a fresh
  volume (7 `market_*` tables, 27 instruments, 60 chain rows); a real collection pass ran
  against live providers and 8 quotes were written; `./scripts/run-e2e-market.sh` →
  "all assertions passed", exit 0. Provider coverage in the market design spec §1.3 was
  confirmed by live calls to each provider, not read off pricing pages.
- **Test suite, re-run 2026-12-16 after the audit fixes**: `dotnet test src/backend/` →
  **9 suites, 240 tests, 0 failures** (Shared.Unit 4, Annotator.Unit 19, Search.Unit 53,
  Market.Unit 57, Annotator.Integration 6, Collector.Unit 50, Shared.Integration 11,
  Search.Integration 9, Market.Integration 31). Market.Unit is +3 from
  `CorsConfigurationTests`; Market.Integration is −1 because the empty `UnitTest1.cs`
  template left by `dotnet new` was deleted.
- **Diffed mechanically 2026-12-16**: `docker/init-db.sql` vs the `01-init.sql` block of
  `k8s/10-postgres.yaml` — all 9 tables and every index identical; dev RSS list vs
  `k8s/01-configmap.yaml` — 48 vs 40 (gap 1).
- **Everything else**: single-pass static analysis by exploration agents; plausible and
  internally consistent, but not independently re-verified and not runtime-observed.
- **Executed 2026-12-16 (second pass)**: `docker compose -f docker-compose.dev.yml build
  search` succeeds; the same build with the old `./src` context fails with
  `"/src/backend/NetJournal.Shared": not found`. `docker compose config` clean on both dev
  stacks. `docker manifest inspect` confirms all five pinned tags exist.
  `Search.Integration.Tests` re-run on `postgres:17` → 9 tests, 0 failures. The
  `provision-k8s-secrets.sh` key loop was extracted from the shipped script and run with
  piped input: 6 keys read in order, blanks tracked.
- **Not checked**: CI (`azure-pipelines.yml`) beyond reading it, `wiki/`,
  `graphify-out/`. The k8s manifests were read and their env/images enumerated, but **no
  cluster was contacted** — nothing here was observed running on Kubernetes. The full dev
  stack was **not started**: only the search image was built, so collector/annotator wiring
  in `docker-compose.dev.yml` is config-validated, not runtime-observed.
- **Known unexplained**: the collect container logged `Hosting environment: Production` while
  `docker inspect` shows `ASPNETCORE_ENVIRONMENT=Development`; the api container logged
  `Development`. Low impact (collect serves no HTTP and the API-key guard only runs in the
  `api` branch) but **not diagnosed**.