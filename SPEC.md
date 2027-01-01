# NetJournal — System Reality Spec (SDD source of truth)

Date: 2026-12-15 · Amended: 2026-12-16 (adds NetJournal.Market) · Amended: 2026-12-22
(collector source counts re-measured; gaps 27-32 added; absorbed `TODO.md`) · Amended: 2026-12-31
(re-audit against code: SignalR hub + market article routes, `Market.Articles` consumer,
project/service counts) · Status: **ACTIVE**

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

Eleven production .NET 10 projects (+ thirteen test projects) + two Angular 22 apps. Data flow:

```
RSS feeds (48, type=rss)  +  free-tier news APIs (11, type=news)
      │        ↑ source list + per-provider cadence/quota: collector_source / market_provider
      │  Collector (BackgroundService loop, parallel per source)
      ▼
PostgreSQL  articles (+ source_cache)  ──publish──▶  RabbitMQ
      │                                                │
      │                                   queue "annotator" (limit 1)
      ▼                                                ▼
Search API ◀──query── OpenSearch ◀──index── Indexer ◀──AnnotatorDoneMessage── Annotator (LLM enrich)
      ▲
      │  HTTP (Angular app: POST /api/articles/search, GET /api/articles/{id})
      │  + SignalR (Angular app: /hubs/news "articles:new", /hubs/market "market:changed")
Angular 22 SPA (search + article detail + markets)
```

Kubernetes orchestration (`k8s/`): **four Deployments** (annotator, search, frontend, indexer) plus
**one CronJob** — `22-collector.yaml` runs `CollectWorker` for a single collection cycle every
30 minutes (`*/30 * * * *`, `concurrencyPolicy: Forbid`); the per-source schedule lives in
`collector_source.cadence_minutes`, and 30 min is the floor set by the tightest seeded cadence
(guardian). Dev via
`docker-compose.*.yml`; schema from `docker/init-db.sql` (mirrored in `k8s/10-postgres.yaml`).
No EF migrations. CI/CD: `azure-pipelines.yml` Test→Build(5 GHCR images: collector, annotator,
indexer, search, frontend)→Deploy(secret
gate + sed tag pin + kubectl apply).

**NetJournal.Market (added 2026-12-16)** is now four .NET projects: `NetJournal.Market` (the
management API **and the SignalR hub**), `NetJournal.Market.Core` (domain and pipelines),
`NetJournal.Market.Worker` (the pipelines — run modes `collect` | `articles` | `backfill`, where
`articles` is only the DISPATCHER that publishes `MarketArticleRequested` and never calls the
LLM) and `NetJournal.Market.Articles` (the consumer that turns those requests into LLM drafts,
queue `market-articles`, `ConcurrentMessageLimit = 1` per host). It has **no k8s manifest and
no pipeline job** — `azure-pipelines.yml` contains no `market` reference, so nothing in CI builds
or deploys it. It **does** have an admin app as of 2026-12-17
(`src/frontend/netjournal-market-admin`, Angular 22). It ships as **three** images — the API, the
worker and the articles consumer:

```
free market-data providers (8 verified, §1.3 of the market design spec)
      │  MarketCollectWorker — run mode `collect`, one pass then exit
      ▼
PostgreSQL  market_provider / market_instrument / market_instrument_source /
            market_provider_usage / market_quote / market_collection_run
      │
      ├── NetJournal.Market — the management API (Web SDK, :5001 in dev) + SignalR hub
      │        ▲ HTTP CRUD + runs + articles review + hub `/hubs/market`
      │        └── market-admin (Angular 22) — src/frontend/netjournal-market-admin
      │
      └── MarketArticlesWorker — run mode `articles` (DISPATCHER): picks instruments that
           moved and publishes one MarketArticleRequested per (topic, language)
                ▼  RabbitMQ queue "market-articles" (ConcurrentMessageLimit = 1 per host)
           NetJournal.Market.Articles — asks the local LLM for a FR and an EN draft from
           market_quote + NetJournal article headlines, stores them as `draft` for review
```

**Market is part of the NetJournal product, not a separate stack (2026-12-20).** It shares the
main Postgres, broker and network. `docker-compose.dev.yml` and `docker-compose.e2e.full.yml`
each run all three run modes; the standalone `docker-compose.market.dev.yml` was deleted after
its services were merged (env entries diffed one-for-one, nothing dropped).

**One e2e file (2026-12-23).** `docker-compose.market.e2e.yml` and `scripts/run-e2e-market.sh`
were deleted once their `verify` service moved into `docker-compose.e2e.full.yml`. That service
is the deterministic gate — seeded schema + management CRUD assertions, no LLM and no live
provider call — and it sits behind `profiles: ["market"]` on purpose: the full stack is normally
run with `--abort-on-container-exit`, and `verify` exits as soon as its assertions finish, which
would abort every other container including the Playwright run. Invoke it explicitly:

    docker compose -f docker-compose.e2e.full.yml --profile market run --rm verify

`scripts/verify-market-e2e.sh` (the assertions themselves) is kept; only the driver and the
standalone compose file went away.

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
  for the by-id route. (Indexing is no longer here — see §4.3b `NetJournal.Indexer`.)

**NetJournal.Market** (added 2026-12-16; routes re-read from `Program.cs` 2026-12-31)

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
| `/api/market/articles/published` | GET | query-string `language?` | published rows only — there is no `status` parameter to pass |
| `/api/market/articles/subjects` | GET | query-string `language` (required), `minMovePct?` (2), `count?` (5, clamped 1-50) | the app's home rail: one note per subject, newest session first |
| `/api/market/articles/{id:guid}` | GET / PUT | PUT body `ArticleUpdateRequest` | a published article (404 for missing **and** for unpublished) / title+body edit |
| `/api/market/articles/{id:guid}/regenerate` | POST | — | publishes a `MarketArticleRequested` and answers **202 Accepted** immediately; the row carries `regenerating_at` until the pass finishes (a marker older than 15 min is treated as a crashed process) |
| `/hubs/market` | SignalR | — | the consoles' live channel; the server pushes exactly one event, `market:changed` |

- Same `X-API-Key` / CORS / Swagger / `ValidationFilter<T>` conventions as Search
  (`MarketProviderValidator` in `Validators/`).
- **SignalR hub** (`/hubs/market`, `MarketHub`): no hub methods — the server only ever pushes,
  and it pushes one thing: `market:changed` with the change source (`collect`, `backfill`,
  `articles`, `regenerated`, `review`). The path does not start with `/api`, so the API-key
  middleware does not gate it; the hub carries no auth. `MarketChangedConsumer` (receive
  endpoint `market-changed`) is the only hinge between broker and hub, and it lives in the API
  process because that is the one holding `IHubContext<MarketHub>`.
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
| `ArticleCollected(Guid ArticleId)` | Collector `CollectArticlesHandler`; Annotator-Retry `RetryAnnotateWorker` | Annotator `AnnotateConsumer` | **"annotator"**, `ConcurrentMessageLimit = 1` |
| `AnnotatorDoneMessage(Guid ArticleId, EntityMetadata Metadata)` | Annotator `AnnotateHandler` (success only) | Indexer `IndexerConsumer` | convention (consumer class name) |
| `MarketChangedMessage(string Source)` | Market.Core handlers via `MarketChanges.NotifyAsync` (sources `collect` / `backfill` / `articles` / `regenerated` / `review`) and `Market.Articles` `MarketArticleConsumer` | Market API `MarketChangedConsumer` → SignalR `MarketHub` event `market:changed` | **"market-changed"** |
| `MarketArticleRequested(TopicKey, Language, ArticleId?)` | `GenerateMarketArticlesHandler` (daily dispatcher pass; `ArticleId` set = a regenerate request from the admin console) | `Market.Articles` `MarketArticleConsumer` | **"market-articles"**, `ConcurrentMessageLimit = 1` |
| `ArticlesBatchIndexed(Guid BatchId, int TotalCount)` | Indexer `IndexerConsumer` **and** Annotator `AnnotateHandler` (terminal outcomes), via the shared `BatchCompletion` helper — see §4.3b | Search `ArticlesBatchIndexedConsumer` → SignalR `NewsHub` event `articles:new` | **"articles-batch-indexed"** |

### 3.3 Data model

- `Article` (record): `Id, Title, Content, Url, SourceName, SourceType, PublishedAt?, CollectedAt, Status, Metadata (JsonDocument), CreatedAt, UpdatedAt, BatchId?` (trailing, nullable — rows collected before 2026-12-31 carry none); computed `UrlHash` = SHA256(Url). Factory `Article.New` defaults status `"pending_annotation"`, metadata `{}`. `BatchId` is one collector cycle: the handler stamps it on every row it inserts, and the completion check (§4.3b) counts per batch.
- Statuses in use: `pending_annotation` → `annotated` → `indexed` | `failed` | `skipped`.
  `annotated` is written by the Annotator **before** it publishes `AnnotatorDoneMessage`;
  `indexed` is written by the Indexer after the OpenSearch write, and is the only proof the
  document exists. A row whose index write was lost stays `annotated`.
- `SourceCacheEntry` (record): `SourceUrl, ETag?, LastModified?, NextAttemptAtUtc?`.
- `EntityMetadata`: `Companies/Persons/Countries/Cities/Events/Tags` (`string[]`, default `[]`), `EventDate?`, `Empty` singleton.
- SQL (`docker/init-db.sql`): `articles` (url UNIQUE, url_hash TEXT UNIQUE, metadata JSONB, GIN index, `batch_id UUID NULL` + `(batch_id, status)` index; naive `TIMESTAMP` columns) + `source_cache` (TIMESTAMPTZ columns, `ON CONFLICT DO UPDATE`). No migrations tool.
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

- Collector: `ConnectionStrings:Postgres|RabbitMQ`, `Collector:PollingIntervalHours|PollingIntervalMinutes`, `Collector:MaxArticlesPerCycle` (**per source**, not per cycle), `Collector:MaxParallelSources` (default 2), `Collector:UserAgent`.
  - **`Collector:Sources[]` is gone** (2026-12-22): the list is `collector_source` in the database
    and `Program.cs` no longer binds it. The block still sitting in
    `appsettings.Development.json` is dead config.
  - Rows become `SourceConfig`: `Type`, `Url`, `RateLimit`, `Name?`, `CssSelector?`,
    `ArticleXpath?`, `Provider?` (read only when `Type = "news"`), plus `ProviderId?` and
    `RatePerDay?` so the quota gate can run. Cadence comes from the source row or, failing that,
    its provider (§4.1). **`Url` is the `source_cache` key and is logged**, so it must never carry
    a credential.
  - Dev sets `Collector__MaxArticlesPerCycle=3` and
    `Collector__PollingIntervalMinutes=${COLLECTOR_POLL_INTERVAL_MINUTES:-10}` → a 10-minute
    in-process loop. **0 minutes (the unset default) means one cycle then exit**, which is the
    CronJob contract. `PollingIntervalHours` no longer reaches the worker: it survives only as the
    429 `Retry-After` cap inside the four reader builders. Prod sets
    `COLLECTOR__POLLINGINTERVALHOURS: "6"` and no caps (code defaults 2000 / 2).
  - **A missing news provider key is a startup failure, not a skipped source**: `NewsReaderBuilder`
    throws while DI resolves the reader, which takes the whole collector down. Hence the `:-`
    defaults in `docker-compose.dev.yml`.
- Annotator: `ConnectionStrings:*`, `Llm:Endpoint` (default `http://localhost:1234/v1`), `Llm:Model` (`gpt-oss-20b`), `Llm:ApiKey` (`none`), `Llm:MaxAttempts` (3), `Llm:RetryDelayMs` (1500). One scalar `(endpoint, model)` pair per process — the N-instance shape is a deployment manifest (one compose block per host), never an app-config array.
- Annotator-Retry: `ConnectionStrings:Postgres|RabbitMQ`, `Retry:IntervalMinutes` (10), `Retry:StaleMinutes` (60), `Retry:BatchSize` (20). No `Llm:*` — it re-announces, it does not annotate. `IntervalMinutes` 0 → one sweep then exit (K8s CronJob).
- Index-Reconciler: `ConnectionStrings:Postgres|OpenSearch`, `OpenSearch:IndexName`, `Reconcile:IntervalMinutes` (30), `Reconcile:BatchSize` (500). No broker leg and no LLM. `IntervalMinutes` 0 → one pass then exit (K8s CronJob). Re-indexes `annotated`/`indexed` rows OpenSearch does not hold, straight from the metadata already on the row; re-indexes **nothing** when the cluster is unreachable, because a down cluster is not proof that documents are missing.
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

### 3.5 Observability & health (added 2026-12-27)

All **nine** .NET services are `WebApplication` (Web SDK) and bind Kestrel on `:8080`
(`ASPNETCORE_URLS` is set in every Dockerfile, because Kestrel otherwise defaults to `:5000`).
Each serves exactly two probe routes, mapped by
`NetJournal.Shared.Infrastructure.Health.NetJournalObservability`:

| Route | Probes | Meaning |
|---|---|---|
| `/health/live` | nothing | the process is up — green even while a dependency is down |
| `/health/ready` | the dependencies this service has | the ones it cannot work without |

- `AddNetJournalHealthChecks(postgres?, openSearch?)` registers a check **only for a connection
  string that is present**, so a worker with no OpenSearch leg is never marked unready by a
  cluster it never talks to.
- **The broker is deliberately not probed here.** MassTransit registers its own check named
  `masstransit-bus`; adding one would report the same RabbitMQ twice and make `/health/ready`
  ambiguous about which probe failed. LIMIT of that check: a bus with no receive endpoint (the
  publish-only shape Collector and Annotator.Retry use) reports Healthy once the bus has Started
  **without probing the connection**. Do not read a healthy `masstransit-bus` on a publisher as
  proof the broker accepts connections.
- Neither route starts with `/api`, so the Market API-key middleware does not gate them — a probe
  that needs a key is not a probe.

**Telemetry leaves over OTLP, not the Prometheus text format.** `AddNetJournalTelemetry()` calls
`builder.AddOpenTelemetry()` with ASP.NET Core + HttpClient instrumentation and
`AddRuntimeInstrumentation()` for metrics, plus an OTLP exporter on both signals. `service.name`
is seeded from `IHostEnvironment.ApplicationName`, so services are distinguishable in the backend
without a per-service config key. There is **no `/metrics` endpoint**:
`prometheus-net.AspNetCore` was removed when this shape was adopted, so a scrape config pointed at
a service would 404.

```
.NET services ─OTLP :4317─▶ otel-collector ─prometheus exporter :8889─scraped by─▶ Prometheus
                                              └─otlp/traces──────────────────────▶ Jaeger
                                     both read in Grafana (:3000)
```

- **Logs are deliberately NOT wired into telemetry.** The log sink stays OpenSearch (Serilog);
  duplicating logs into the telemetry backend would mean two places to look during an incident.
- **KNOWN GAP — the broker hop is not traced.** MassTransit's OpenTelemetry instrumentation is not
  referenced, so trace context does not survive a publish/consume boundary: a trace spanning
  Collector → queue → Annotator appears as **two unrelated traces**. Do not read traces as
  evidence about end-to-end latency until that is fixed.
- Monitoring is **not** a start-up dependency: no pipeline service has a `depends_on` on the
  collector, so a collector that is down costs observability only — the exporter drops and logs.
- Config lives in `docker/monitoring/` (collector, Prometheus, Grafana provisioning) and the five
  services are wired in `docker-compose.dev.yml`. Image tags are pinned and were confirmed to exist
  upstream; the stack was started and verified live on 2026-12-27 (all three Prometheus targets up).

**DI invariant — bites twice in this codebase.** MassTransit registers `IPublishEndpoint`
**scoped**, and handlers are registered scoped. A `BackgroundService` is a singleton
`IHostedService`, so injecting either directly is a captive dependency that **DI validation
rejects outright**: the host fails to build with *"Cannot consume scoped service
'MassTransit.IPublishEndpoint' from singleton"*. Validation is ON in Development, so such a
service is unbuildable there. Both publish-capable workers therefore take `IServiceScopeFactory`
and resolve the publisher from a scope per cycle/tick (`CollectWorker`, `RetryAnnotateWorker`).
Note that switching a service from `Host.CreateApplicationBuilder` to
`WebApplication.CreateBuilder` — done to all eight here, for the probes above — **turns that
validation on**, so it surfaces any such violation at start-up rather than in review.

## 4. Per-service behavior spec

### 4.1 Collector (Web SDK — serves `/health`; K8s CronJob)

- `CollectWorker` waits for a RabbitMQ round-trip (250 ms poll, 60 s fail-open), then runs one
  `CollectArticlesCommand` cycle. `Collector:PollingIntervalMinutes` unset/0 → **stop the host and
  exit** (a failed cycle sets `Environment.ExitCode = 1`, so the K8s Job reports it); `>0` → repeat
  on that interval, which is the shape the dev compose uses. **It is a K8s CronJob**
  (`k8s/22-collector.yaml`, `*/30 * * * *`, `concurrencyPolicy: Forbid`).
- Each cycle: `Parallel.ForEachAsync` over all `ISourceReader`s, degree `MaxParallelSources`.
  Per source: conditional fetch (`If-None-Match`/`If-Modified-Since`, 304 → skip) →
  `InsertUniqueAsync` (`ON CONFLICT (url_hash) DO NOTHING`) → publish `ArticleCollected`
  per genuinely new article → upsert `source_cache`. The cycle stamps **one `BatchId`** on
  every row it inserts (§3.3) — the unit the completion check counts (§4.3b). Per-source
  try/catch isolation: one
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
  be observed rather than being guessed). An unlisted provider throws. The builder therefore knows
  **exactly four** providers; `gdelt` and `alphavantage` appear here only as absences, never as
  wired providers.
  Two facts worth carrying: Guardian is the **only** one of the six that returns real article text
  on a free tier (`fields.body`, 3–4k chars — the others give a snippet), and NewsData's free
  `content` field is the literal string `ONLY AVAILABLE IN PAID PLANS`, which is therefore
  excluded from the body candidates so it can never be stored as an article body.
  **Credentials:** the config row stores the env-var NAME; `IConfiguration` resolves the value.
  The key is appended to the *request* URL only, never to `SourceConfig.Url` — that value is the
  `source_cache` Postgres key and is printed in every log line, so a key in it would persist the
  secret to the database. `ConditionalFetcher` takes an optional `requestUrl` for exactly this.
- **The source list lives in the database, re-read every cycle** (2026-12-22). `collector_source`
  (`docker/init-db.sql:80-92`) holds `type`, `url UNIQUE`, `name`, `rate_limit`, `provider_id` FK,
  `cadence_minutes`, the two scraper columns and `enabled`. `ICollectorSourceRepository.GetEnabledAsync`
  is **read-only** — one method, no CRUD, because an admin console for this registry is a separate
  undecided piece of work. `CollectArticlesHandler` builds one reader per row *inside* the cycle
  (try/catch per row: a source that cannot be built is logged and skipped, never fatal) and then runs
  the same bounded-parallel fan-out as before.
  Seeded by `docker/seed-collector.sql`: **55 sources — 48 `type=rss` + 7 `type=news`**
  (marketaux ×2, guardian ×2, newsdata ×2, finnhub ×1), 39 of them linked to a provider.
  `api`/`scraper` are still seeded zero times.
  **This closes gap 1's class of drift**: there is now *one* list. `Collector:Sources` in
  `appsettings.Development.json` is **dead config** — 55 entries nothing reads, kept only as the
  provenance the seed was generated from. The prod mirror `k8s/01-configmap.yaml` still carries its
  own 48 and is a stale mirror of dev, not a second environment.
- **Cadence and quota are implemented** (2026-12-22), and they are *different* things:
  - **cadence** = freshness — `cadence_minutes` on the source, falling back to the provider's.
    `ConditionalFetcher` anchors `source_cache.next_attempt_at` to `now + cadence` on a 2xx and
    **re-anchors on a 304** (the trap: an unchanged feed would otherwise stay unscheduled forever).
    NULL means unscheduled — polled every cycle, which is what every RSS feed wants.
  - **quota** = allowance — `market_provider.rate_per_day`, enforced by `market_provider_usage`.
    `ConditionalFetcher` counts the attempt **before** the request (so a 404 still costs its
    allowance) and, once spent, anchors to the next midnight and skips with no HTTP call.
  - The gate sits in the fetcher, **not** the handler: counting in the handler would bill calls the
    fetcher then skips on cooldown.
  - A provider with **no key** now degrades from a fail-fast-at-boot throw to a **per-cycle skip with
    a loud log** — quieter by design, and the reason `ProviderWithoutKey_ShouldSkipTheSource_WithALoudLog`
    exists.
  - `source_cache.updated_at` is **last write, not last success** — a 304, a 429 and a 200 all bump
    it. Read `next_attempt_at`, not `updated_at`, to decide whether a source is being harvested.
- **Cadence is the schedule; the CronJob interval is only its floor.** Nothing can be fetched more
  often than `*/30 * * * *` allows, so 30 min was chosen as the tightest seeded cadence (guardian).
  RSS rows are pinned to `cadence_minutes = 60` by `docker/seed-collector.sql` rather than left
  NULL — NULL means "unscheduled", i.e. polled on whatever interval the CronJob happens to use.
  Tightening the schedule spends no extra provider quota: `ConditionalFetcher` skips a source whose
  `next_attempt_at` is still ahead **before** opening a connection. Design:
  [`docs/superpowers/specs/2026-12-22-news-source-cadence-design.md`](./docs/superpowers/specs/2026-12-22-news-source-cadence-design.md).

### 4.2 Annotator (Web SDK — serves `/health`)

- `AnnotateConsumer` (`IConsumer<ArticleCollected>`, queue "annotator", concurrency 1) →
  dispatcher `AnnotateCommand(id)`.
- `AnnotateHandler`: load article; empty content → fetch+clean body via
  `HtmlArticleBodyFetcher` (30 s timeout); empty body → status `skipped`; fetch/LLM
  exception → `failed`; success → persist metadata, status `annotated`, publish
  `AnnotatorDoneMessage` (**only on success**). Every **terminal** write (`skipped`,
  `failed`) also runs the batch completion check (§4.3b): when a batch's last treated row
  fails rather than indexes, this is where its completion is observed.
- LLM: OpenAI SDK against an OpenAI-compatible endpoint; French system prompt; **text mode**
  (no `response_format` — gpt-oss-20b rejects `json_object`); first JSON object extracted
  from free text; retry on empty/truncated output (`Llm:MaxAttempts`, `Llm:RetryDelayMs`).
- `RetryAnnotateWorker` — lives in **`NetJournal.Annotator.Retry`**, its own single-instance
  app (not in the Annotator host): with N annotation instances, N sweeps would each re-publish
  every stale row, and Competing Consumers dedupes *delivery*, not *production*. Publish-only
  bus — no consumer, no `ILlmClient`. Sweeps `pending_annotation` older than
  `Retry:StaleMinutes`, every `Retry:IntervalMinutes`, batch `Retry:BatchSize` (code defaults
  60 / 10 / 20). `failed` is deliberately **not** swept. **No retry cap** (documented
  `shortcut:` in code).

### 4.3 Search (Web SDK — the query API + the news hub; amended 2026-12-31)

- Handlers call `ISearchRepository.SearchAsync` and the by-id route reads Postgres.
- **No longer query-only (decision reversal, 2026-12-31):** this service hosts the app's news
  live channel — `AddSignalR` + `NewsHub` (`/hubs/news`, one event `articles:new`, payload one
  object with fixed lowercase keys `batchId`/`count` — `SendAsync` on `IClientProxy` is a
  `ClientProxyExtensions` extension forwarding to its single interface member `SendCoreAsync`
  (verified by reflection on the .NET 10 ref pack), and a dictionary's keys survive any
  serializer naming policy) + `ArticlesBatchIndexedConsumer` (receive endpoint
  `articles-batch-indexed`). The same hinge shape as Market's `MarketChangedConsumer`, and the
  broker leg mirrors the Indexer's wiring (Development fallback; outside it a missing
  `ConnectionStrings:RabbitMQ` is a startup failure). The hub path does not start with `/api`,
  so the API-key middleware does not gate it; the hub carries no auth. The earlier
  "query-only / no consumer lives here" line and the Program.cs comment that went with it are
  superseded by this decision.

### 4.3b Indexer (Web SDK — serves `/health`; added 2026-12-23)

- See §3.1. `IndexerConsumer` on `AnnotatorDoneMessage`: reload article from Postgres →
  `searchRepository.IndexAsync`. Facet casing: DB/LLM side PascalCase vs lowercase reader was
  a past bug class — index-side field naming must stay consistent (see memory
  `index-facets-casing-fix`).
- **Batch completion (added 2026-12-31):** after the `"indexed"` update the consumer runs the
  shared `BatchCompletion` helper — when no row of the article's batch is still in
  `pending_annotation`/`annotated`, it publishes `ArticlesBatchIndexed(BatchId, TotalCount)`,
  best-effort (a broker that is down costs the notification and nothing more). `TotalCount`
  counts the batch's **successes only** — annotated + indexed; failed and skipped rows complete
  the batch but are deliberately not announced (revised 2027-01-01 from "every treated row").
  The Annotator's terminal paths call the same helper (§4.2): whichever process
  observes the batch's last transition fires; a rare double-fire is deduped client-side on the
  BatchId. Legacy rows (`batch_id` NULL) never fire it.
- `ISearchRepository` / `SearchRepository` live in `NetJournal.Shared` so both this worker and
  the Search API depend on the abstraction, never on `OpenSearch.Client`.

### 4.4 Frontend — netjournal-app (Angular 22)

- Routes (all eager): `''` → redirect `search`; `search` → `SearchComponent`;
  `article/:id` → `ArticleDetailComponent`; `markets/articles/:id` →
  `MarketArticleDetailComponent` (declared before `markets` so the concrete segment is not
  shadowed); `markets` → `MarketsComponent`; `**` → redirect `search`.
- `ArticleService`: `POST {apiBaseUrl}/api/articles/search` (body `ArticleSearchQuery`),
  `GET {apiBaseUrl}/api/articles/{id}`. `apiBaseUrl`: dev `http://localhost:5005`
  (5000 is held by macOS AirPlay Receiver), prod `''` (same-origin).
- `MarketService`: reads the Market API (`marketApiBaseUrl`: dev `http://localhost:5001`,
  prod `''`): instruments, quotes, published articles (EN/FR), a published article by id, and
  the home-page subject rail. The published endpoints filter status in SQL — no `status`
  parameter exists to pass.
- **Realtime (added 2026-12-31):** `RealtimeService` (`core/realtime.service.ts`) holds two
  SignalR connections — the Search API's `/hubs/news` (`articles:new` → an accumulating
  "N new articles" banner, deduped on the batch id, with **Go home** / dismiss; it never
  interrupts a search in progress) and the Market API's `/hubs/market` (`market:changed` → on
  the Markets page only: a silent refresh of data and AI articles plus a "market data updated"
  notice that stays until dismissed and stacks above the articles banner when both are pending
  (revised 2027-01-01 from a ~4 s auto-dismiss toast); silence everywhere else).
  `@microsoft/signalr` ^11.0.0, the same version the
  admin console pins; both connections use `withCredentials: false` and automatic reconnect.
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
- Tests: **Vitest 4.1** via `@angular/build:unit-test` (jsdom, **13 spec files** as of
  2026-12-31; 189 unit tests per `PROGRESS.md`, re-run that day — not re-run by this audit);
  **Cypress 16** e2e (search, article-detail) — `cypress run` passes: 15 tests
  across 2 specs, re-run 2026-12-22. An earlier revision of this line claimed the run was
  blocked at the webpack preprocessor (Cypress 16 + Node 22, `node:` scheme); that block was
  cleared 2026-12-17 by using `/// <reference types="cypress" />` instead of `import 'cypress'`.
  Playwright deps installed but unused.
- Design (unslop pass 2026-12-22): three palettes on `[data-palette]` — ink (default), paper,
  lagoon — switched by a fixed pill in `app.component.ts` that overlaps result cards (kept on
  request). Facet and metadata labels are sentence case at weight 500 with muted icons; the
  card byline carries the accent as provenance; transitions name their properties; the lagoon
  radial wash and its `--bg-image` token were removed.

### 4.5 Market (one image, four run modes — added 2026-12-16; backfill added 2026-12-25)

- The run-mode branch lives in `Market.Worker/Program.cs`, read **before** any other DI:
  `collect` → `MarketCollectWorker`; `articles` → `MarketArticlesWorker` (the dispatcher);
  `backfill` → `MarketBackfillWorker`. The default is `collect`, so a bare `docker run`
  harvests quotes; there is **no `api` branch here any more** — that lives in
  `NetJournal.Market`, which is always a `WebApplication`, and `NetJournal.Market.Articles` is
  the consumer host. Each worker calls
  `IHostApplicationLifetime.StopApplication()` in a `finally` so the CronJob pod completes; a
  pass exception sets `Environment.ExitCode = 1`.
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
- **articles** (`GenerateMarketArticlesHandler` — the DISPATCHER half): picks instruments that
  moved and publishes one `MarketArticleRequested` per (topic, language) still missing a draft;
  it never calls the LLM itself. Reports `{Candidates, Queued, Skipped}`. The LLM pass lives in
  `NetJournal.Market.Articles` (`MarketArticleConsumer`, queue `market-articles`,
  `ConcurrentMessageLimit = 1` per host — one local model cannot serve parallel full-article
  generations): builds the context from `market_quote` + NetJournal article headlines, asks for
  a FR and an EN draft, stores them as `draft`, counts untraceable figures (log lines only) and
  announces every write/regenerate as a `MarketChangedMessage`.
- **backfill** (`BackfillMarketHandler`, added 2026-12-25): one pass that loads historical daily
  bars so the Markets page can offer ranges deeper than "since collection started". Unlike
  collect it does **not** stop at the first provider that answers — it walks the whole chain and
  **merges** every position's history into one set per instrument (union by date; on a conflict a
  solid source beats `yahoo`, the registry's only unofficial provider, which fills only the dates
  nobody solid covers), then upserts that once. No session gate and no instrument-row mutation
  (`next_attempt_at`/`last_fetched_at` belong to the collect schedule); every HTTP attempt is
  still counted **before** it is made. `Market:BackfillFrom` (default 5 years ago) and
  `Market:MaxParallelFetches` drive it. A wrapper without a history endpoint throws
  `NotSupportedException`, which moves the instrument to the next position instead of failing.
- **api**: see §3.1. Postgres for data; RabbitMQ for the `market-changed` receive endpoint that
  feeds the SignalR hub; OpenSearch for the log sink only. The hub carries no auth.
- Provider coverage and the free-tier limits are recorded in
  `docs/superpowers/specs/2026-12-15-market-intelligence-design.md` §1.3, verified by live
  calls, not by reading pricing pages alone.

---

## 5. Known gaps & deviations (reality audit, 2026-12-15; §5.1 added 2026-12-16; §5.4-§5.5 added 2026-12-22)

Tracked here so specs don't accidentally enshrine them as intended behavior. Each is a
candidate for a future feature spec — none is fixed by this document. Numbering is
continuous across §5, §5.1, §5.4 and §5.5. This section is also the running list of planned work
not yet in a sprint: it absorbed `TODO.md` on 2026-12-22, which is deleted.

1. **Two hand-mirrored source lists — drifted AGAIN, re-measured 2026-12-22.** Dev
   `appsettings.Development.json` carries **55** sources (48 `rss` + 7 `news`); prod
   `k8s/01-configmap.yaml` carries **48, all `rss`, zero news**. The two lists differ by **39
   URLs**: the 32 BNP feeds (dev has the corrected `/fr/Rss/` `/en/Rss/` pattern from 2026-12-20,
   prod still has `/RSS/fr-FR/` `/RSS/en-US/`) plus the 7 news sources. The 2026-12-16 fix — prod
   was 8 feeds short, now aligned — was real and has since been undone by the BNP URL correction,
   which never reached the configmap. The *risk* named here in December is the same risk that
   materialised: the two files are maintained by hand and nothing diffs them.
   **Partly closed 2026-12-22, and not by fixing this instance.** The dev stack no longer keeps a
   hand-maintained list at all — it reads `collector_source` from the database, seeded by
   `docker/seed-collector.sql`. So there is one list for dev, and the class of drift that produced
   this gap is over. **The 39-URL difference between dev and `k8s/01-configmap.yaml` still stands**:
   that manifest is a stale mirror of dev, not a second environment, and nothing syncs it.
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
    generation (in `MarketArticleConsumer`) and its result reaches **only log lines** — the
    dispatcher's pass result no longer carries it (`{Candidates, Queued, Skipped}`);
    `market_article` has no column for it, so the review UI cannot see which drafts carry
    unverified figures.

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

### 5.4 Collector gaps (open as of 2026-12-22)

27. **~~No scheduled cadence for quota-limited sources.~~** — **CLOSED 2026-12-22, implemented.**
    Cadence and the quota gate both shipped; see §4.1. What was built differs from what was
    *proposed* here in two ways worth recording:
    - The proposal was "anchor `next_attempt_at` instead of clearing it — ~15 lines, `NetJournal.Shared`
      not touched". **That under-scoped it.** The provider registry itself moved into `Shared`
      (`MarketProvider`, `IMarketProviderRepository`, `IMarketProviderUsageRepository`) and a new
      `collector_source` table + repository were added, because a cadence with nowhere to be stored
      is not a feature.
    - The proposal was **360 min for all four providers**. The shipped values are **per provider and
      derived from the real published caps** (marketaux 480, guardian 30, newsdata 60, finnhub 60) —
      see gap 28. The uniform 360 was sized against a figure that turned out to be wrong.
    - **Still true of the original gap:** the global polling interval is unchanged, and cadence is a
      floor under it rather than a replacement.
28. **~~The published free-tier limits of the four news providers are not recorded anywhere in this
    repo~~** — **RESOLVED 2026-12-22.** The figures are now recorded in
    [`2026-12-22-news-source-cadence-design.md`](./docs/superpowers/specs/2026-12-22-news-source-cadence-design.md)
    §Facts and seeded into `market_provider`. Two of the numbers this gap quoted were **wrong**:
    marketaux is **25/day, not 100** (four times tighter), and guardian is **500/day**, which settles
    the 100-vs-500 dispute this gap left open.

    | provider | per min | per day | cadence | share of cap |
    |---|---|---|---|---|
    | marketaux | — | **25** | 480 min | 24% |
    | finnhub | **60** | — (none published) | 60 min | n/a |
    | guardian | 1 call/sec | **500** | 30 min | 19% |
    | newsdata | 30 credits / 15 min | 200 **credits** | 60 min | 24% |

    **What is still not verified:** these are documentation figures, not live 429s. Newsdata's unit is
    *credits*, and it is **not verified that one request costs one credit** — which is why
    `docker/seed-collector.sql` seeds newsdata with `rate_per_day = NULL` rather than 200. A wrong
    allowance is worse than none: the counter would close the gate early and look like a dead
    collector. Its 60-minute cadence is the throttle until the credit cost is measured.

### 5.5 Frontend gaps & accepted deviations (as of 2026-12-22)

Carried over from the 2026-12-22 unslop pass, which landed the copy, colour, motion and layout
fixes across both Angular apps and deliberately left these. Gaps 29-32 are **open**. The four
bullets at the foot of this section are either **done** or **accepted as-is** — recorded so the
reasoning is not lost and a later pass does not "fix" them by accident.

29. **The product figure is unverified.** `CLAUDE.md` says the collector harvests "~2000 articles
    per cycle". The running index held **430–436 articles** on 2026-12-22. Either the figure is
    aspirational or the collector is under-delivering; decide which, then fix the doc or the
    collector. Note `Collector:MaxArticlesPerCycle` is a **per-source** cap, so the cross-source
    total is sources × cap (gap 14) — the "~2000 per cycle" reading may simply be wrong about the
    unit.
30. **No timestamp signature.** Every time should be mono, muted, one format, and right-aligned
    where it is a column. `netjournal-app` has **no mono family** today; the market admin has one.
31. **The card carries the accent twice** — the byline and `Read source`. The byline stays on the
    accent on request; quieting the link is the open alternative.
32. **Source-name casing is inconsistent in the stored data** (`fortuneGREECE.com`, `myfin.by`).
    Removing the CSS uppercase exposed it. A data issue, not a styling one.
33. **Provider/instrument CRUD does not broadcast `market:changed`** (agreed TODO 2026-12-31,
    low priority): the six Create/Update/Delete handlers for `market_provider` and
    `market_instrument` never call `MarketChanges.NotifyAsync`, so an admin edit reaches other
    viewers (a second console tab, the app's Markets page) only at the next collect/backfill
    run. The fix is the same best-effort notify the pipelines already use.

**Accepted, not open** — recorded so a later pass does not "fix" them by accident:

- **Dashboard dead band.** The page ends ~230px above the fold because the content is genuinely
  short at current volume. Filling it would mean inventing content, so it was left.
- **Floating palette switcher** (`netjournal-app/src/app/app.component.ts:44`) overlaps an article
  card. Left in place on request.
- **Admin terminal + graphite palettes** render correctly: both inherit the `.grid-2` fix, the run
  panel sizes to its content, and the dead band is the only slack left.
- **Both test suites were run by the requester**, not by the agent (the Bash tool's safety
  classifier was down for that session): `netjournal-app` 10 files / 52 tests,
  `netjournal-market-admin` 10 files / 123 tests.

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
- **Re-measured 2026-12-22 (Collector source lists, read not run)**: dev
  `appsettings.Development.json` = 55 sources (48 `rss` + 7 `news`); prod
  `k8s/01-configmap.yaml` = 48 sources, indices 0-47 contiguous, all `rss`, `Name` on 40 of 48,
  `COLLECTOR__POLLINGINTERVALHOURS: "6"`. URL sets diffed programmatically: **39 differ** — 32 BNP
  (pattern) + 7 news. *(Superseded later the same day: the list moved into the database, so
  `appsettings.Development.json` and the `Collector__Sources__*` env vars are no longer read by
  anything. The 39-URL drift between dev and `k8s/01-configmap.yaml` still stands as a fact about
  that manifest.)*
- **Implemented and verified 2026-12-22 — the source registry, cadence and quota gate**
  (gaps 27-28). Design
  [`2026-12-22-news-source-cadence-design.md`](./docs/superpowers/specs/2026-12-22-news-source-cadence-design.md),
  plan [`2026-12-22-news-source-cadence-plan.md`](./docs/superpowers/specs/2026-12-22-news-source-cadence-plan.md).
  What was actually run, as distinct from read:
  - **Test suite re-run: `dotnet test src/backend/` → 9 suites, 335 tests, 0 failures**
    (Shared.Unit 4, Annotator.Unit 19, Search.Unit 53, Market.Unit 122, Annotator.Integration 6,
    Collector.Unit 67, Shared.Integration 17, Search.Integration 9, Market.Integration 38). All
    nine projects ran, including `Shared.Unit.Tests`, which an earlier run silently skipped.
  - **Fresh-volume seed applied to a throwaway `postgres:17`**: all three seeds in
    `/docker-entrypoint-initdb.d` filename order → 15 providers, 55 sources, 39 linked,
    **0 dangling FKs**, no init error. The official entrypoint runs init scripts with
    `ON_ERROR_STOP=1`, so a clean run also proves every statement executed.
  - **The finnhub ordering bug was A/B tested, not reasoned about**: against the same throwaway
    image the pre-fix bare `UPDATE` leaves finnhub `enabled = f` with NULL limits, and the shipped
    upsert leaves `enabled = t / rate_per_min = 60 / cadence_minutes = 60`.
  - **The three feed-name lists were cross-checked programmatically** (seed, `collector-real-feeds.spec.ts`,
    `verify-collector-real-feeds.sh`) and agree; the e2e stacks' 9 feeds are a **subset** of the dev
    55, so `ON CONFLICT (url)` dedupes rather than duplicating.
  - **Not verified:** no e2e suite exercises the cadence itself — the gate is covered by unit tests
    only. The collector has **not** been run against the new registry inside Docker, and the dev
    stack was **not started** for this change. `docker compose config` was not re-run on
    `docker-compose.collector.real.yml`.
- **Frontend, 2026-12-22**: unslop pass over both Angular apps — sentence-case labels, quieted
  chrome accents, named transitions, lagoon wash removed, and `.grid-2` no longer stretches the
  short dashboard panel to the table's height. Both suites re-run by the requester:
  `netjournal-app` 10 files / 52 tests and `netjournal-market-admin` 10 files / 123 tests,
  0 failures. `cypress run` for `netjournal-app` → 15 tests across 2 specs, 0 failures, run
  this session. Rendered and checked on six palette surfaces: search in ink / paper / lagoon,
  admin in ledger / terminal / graphite. Observed index volume that day: **430–436 articles**,
  far below the "~2000 per cycle" figure stated in `CLAUDE.md` (gap 29).
- **Observability, runtime-verified 2026-12-27** (the first part of this project's telemetry to be
  observed rather than read):
  - The monitoring stack was **started for real** — five containers, all pinned tags confirmed to
    exist upstream by `docker manifest inspect`. Prometheus reports **all three scrape targets up**
    (`otel-collector:8889`, `postgres-exporter:9187`, `rabbitmq:15692`) with ~590 metric names
    loaded, including 192 RabbitMQ/Erlang and 347 Postgres ones.
  - **`rabbitmq:3.13-management` enables `rabbitmq_prometheus` by default** — verified by running
    that image and fetching `:15692/metrics` (153 `rabbitmq*` series), not read off a pricing page
    or a blog post. An earlier note in `prometheus.yml` claimed the opposite and was wrong.
  - Grafana provisioned **both** datasources without any manual setup, confirmed over its API
    (`Prometheus` default + `Jaeger`).
  - The `/health/ready` probes answer **200** on a running service, and `annotator-retry` was
    observed to exit(1) on the DI captive dependency and to come up healthy after the fix.
  - **Not verified:** no trace has been observed end-to-end — the MassTransit instrumentation gap
    means the broker hop is untraced, and no service had been emitting OTLP when the stack was
    first started. The frontend suites were not re-run for this change.
- **Re-audited 2026-12-31 against the code** (read, not run — this audit did not start any
  service): §2 project counts from `NetJournal.sln` (24 projects: 11 production + 13 test) and
  the market image count from `docker-compose.dev.yml` (market-api / market-collect+articles on
  the worker image / market-articles-a+b); §3.1 market routes + SignalR hub re-read from
  `NetJournal.Market/Program.cs`; §3.2 message contracts from the message records and every
  `NotifyAsync` / `Publish` call site; §3.5 service count from the nine `Program.cs` files that
  build a `WebApplication`; §4.4 routes from `app.routes.ts` and the spec-file count from
  `find`; §4.5 run-mode split from `Market.Worker/Program.cs` and `Market.Articles/Program.cs`;
  gap 26 from `MarketArticleConsumer`. Backend suite re-run the same day: **13 suites, 420
  tests, 0 failures** (Search.Unit 69 includes the UTC-timestamp regression test). The
  2026-12-15/16/22 sections were **not** re-verified beyond these points.