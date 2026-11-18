# Collector source resilience + parallel per-source collection — design

Date: 2026-11-18 · Status: **APPROVED (revised twice)** — cooldown-state + parallel per-source added per user direction; **PLANNED** (2026-11-18 → `2026-11-18-collector-source-resilience-plan.md`)

## REV 2026-11-18 b (parallèle per-source — supersedes "handler séquentiel")

1. **Collection en parallèle, une source à la fois indépendantes.** "Rechercher sur
   Yahoo ne doit pas interférer avec FT / Google / autre." `CollectArticlesHandler`
   passe d'un `foreach` séquentiel à un fan-out parallèle **borné par un cap
   global** : `SemaphoreSlim` / `MaxDegreeOfParallelism` = `Collector:MaxParallelSources`
   (**défaut 2**, très conservateur pour limiter l'auto-429), configurable.
2. **Indépendance jusqu'au DB + publish (choix (b)).** Chaque source = un pipeline
   complet et isolé : `fetch → InsertUniqueAsync(ses articles) → publish ses
   nouveaux → upsert source_cache`. Un hiccup DB / un 429 sur une source ne bloque
   **ni** le publish **ni** la collecte des autres sources. On accepte N petites
   transactions/cycle (≈40) au lieu d'un COPY bulk.
3. **`source_cache` upsert idempotent** (`ON CONFLICT DO UPDATE`) — N tâches +
   réplicas écrivent la même ligne en parallèle.
4. **`HttpClient` per-instance** (plus `static` par classe) → isolation vraie +
   injection de l'`User-Agent` par reader.
5. **`MaxArticlesPerCycle`** reinterprété comme **cap par source** (chaque source
   ≤ max ; les flux réels en renvoient <100) ; le total cross-source n'est plus
   borné à 2000 (il l'était seulement par l'arrêt précoce séquentiel, incompatible
   avec le parallèle). Changement de sémantique signalé.
6. Au cap **2**, au plus **2 connexions Npgsql** concurrentes (chaque `InsertUniqueAsync`
   ouvre sa propre connection) → bien en deçà du pool (défaut 100). Aucune contrainte
   de pool au défaut.

## REV 2026-11-18 a (cooldown-state — supersedes "cap Retry-After")

1. **Pas de cap fixe sur `Retry-After`.** **État de cooldown par source, persisté
   et partagé** (base). Sur `429` : **pas de `Task.Delay` dans le cycle** — on
   stocke `next_attempt_at = now + délai serveur` et on **skip** la source ce cycle.
   Relançable que si `now >= next_attempt_at`.
2. **Chaque source indépendante** : un 429 ne bloque jamais le cycle ni une autre
   source. Le backoff vit dans la table, pas dans le flux.
3. **Schéma : `init-db.sql` + documenter "recréer le volume `pgdata`" en dev**, pas
   de `EnsureSchemaAsync` au startup.

## Intent / why

The collector polls ~40 feeds every cycle. Today every poll **re-downloads** the
full payload even when nothing changed (wastes bandwidth, raises the chance of a
`429`), and the collection is **sequential**, so one slow or rate-limited source
stalls the others. The downstream dedup
(`InsertUniqueAsync` → `ON CONFLICT (url_hash) DO NOTHING`) already means an
unchanged feed produces **zero** new annotations — so the only real cost of
re-polling an unchanged feed is the **HTTP GET itself**, and the only real cost of
a rate-limited feed is the **repeated retry storm** + the **sequential stall**.

This change makes the collector **polite, cheap, non-blocking, and parallel**:

- send `If-None-Match` / `If-Modified-Since`, short-circuit on `304` (no download,
  no annotation);
- on `429`, record a **per-source cooldown** shared across replicas so a
  rate-limited source backs off *everywhere* at once, without ever delaying the
  cycle;
- **collect sources in parallel** under a global cap, each source a fully
  independent fetch→insert→publish pipeline, so one source's 429/slow/DB hiccup
  never interferes with another's;
- send an honest `User-Agent`; add the verified free finance/press feeds.

## Goals

1. **Conditional GET + shared ETag cache (Postgres).** Each reader stores the last
   `ETag` / `Last-Modified` it saw and sends the matching validator header on the
   next poll. On `304` → "unchanged": return no articles, publish nothing, **do
   not** update the cache. On `200` → parse + **best-effort** upsert new
   validators + clear the cooldown (`next_attempt_at = NULL`).
2. **Per-source cooldown on `429`.** Read the server's `Retry-After`, store
   `next_attempt_at` in `source_cache`, return empty this cycle — **no delay in the
   pipeline**. A source is **skipped** (logged) if `now < next_attempt_at`, checked
   at the start of its task. Shared across replicas via the table.
3. **Parallel per-source collection.** A global `SemaphoreSlim` /
   `MaxDegreeOfParallelism = Collector:MaxParallelSources` (**default 2**,
   configurable). Each source runs the **full isolated pipeline**:
   fetch → `InsertUniqueAsync(its articles)` → publish its new → upsert
   `source_cache`. Per-task isolation: a source's failure (non-cancellation) is
   swallowed + logged and never affects another source.
4. **Honest `User-Agent`.** Config key `Collector:UserAgent`, default
   `NetJournal-Collector/1.0 (+mailto:bbedis@gmail.com)`, injected into
   `RssReader`, `ApiReader`, `Scraper`; overridable by environment.
5. **Anti-bot jitter on HTML scraping.** A small random pre-fetch delay in
   `Scraper`.
6. **Add the verified free feeds** (see *Sources*) to
   `appsettings.Development.json` under `Collector:Sources`.

## Non-goals

- **No source-list-in-DB.** The `Collector:Sources` **static list** stays in
  `appsettings.json`. Only **mutable per-source state** (etag, last_modified,
  cooldown) lives in `source_cache`.
- **No leader election / polling de-duplication.** Replicas still each iterate the
  full source list; the shared cooldown + shared ETag make the *backoff* and the
  *download* shared, not the *poll*.
- **No API-keyed sources.** Alpha Vantage / Finnhub need a key (unverified); Les
  Échos return `403`; GDELT was indeterminate from the build network. Excluded.
- **No general per-source status enum.** `next_attempt_at` is the concrete state
  needed; a `last_status` column is a later extension, not built.
- **No new NuGet package.** `Retry-After` / `5xx` handling stays on the existing
  `Polly.Core`.

## Constraints (project rules)

- **Decoupling / anti-hallucination.** Every external dependency is wrapped behind
  a `NetJournal.Shared` abstraction; the third-party library lives only in the
  concrete wrapper. ETag/cooldown persistence → `ISourceCacheRepository` (Shared) +
  `PostgresSourceCache` (the only file that may `using Npgsql;`).
- **TDD / BDD.** Tests in `NetJournal.Collector.Unit.Tests` (xUnit + NSubstitute +
  FluentAssertions + Bogus). `InMemory`/fakes **only in tests**.
- **Packages.** `dotnet add package <name>` (no `Version="*"`); latest.
- **Per-source isolation preserved** and now extended to DB+publish: a single
  source's 429/cooldown/DB failure never aborts, delays, or blocks the cycle or
  another source.

## Approaches

### Cooldown vs. fixed cap (decided: persisted per-source state)
Fixed cap + `Task.Delay` stalls the cycle, discards the server's backoff intent,
and is private to one process. Persisted `next_attempt_at`, checked at cycle time,
never a pipeline delay → shared, non-blocking, respects the server. *Chosen.*

### DB/publish independence (decided: (b) per-source full pipeline)
Parallel-fetch + bulk-insert-at-end would keep COPY perf but a DB hiccup would
affect all. The user chose **(b)**: each source fetches, inserts its own batch,
and publishes its own new — full independence at the cost of ~40 small
transactions/cycle. At cap=2 that's ≤2 concurrent DB connections. *Chosen.*

### ETag cache storage (decided: Postgres)
Shared across replicas → one `304`/feed/cycle cluster-wide. In-process is private
per pod. *Chosen.*

### Global parallelism cap (decided: 2, configurable)
Without a global cap, parallelizing ~40 sources means up to 40 simultaneous
requests → self-inflicted `429` (paradox against the anti-429 goal). A
`SemaphoreSlim`/`MaxDegreeOfParallelism` = `Collector:MaxParallelSources` (**2**,
configurable) keeps it parallel but gentle. Per-reader `ConcurrencyLimiter`
already prevents cross-source HTTP interference; the global cap bounds the
aggregate. *Chosen.*

### `Retry-After` reachability (decided: status-aware GET)
Today `GetByteArrayAsync`/`GetStringAsync` **throw on any non-2xx**, so `429`/`5xx`
reach Polly only as `HttpRequestException` and the `Retry-After` header is lost,
and a `304` is treated as a failure. Readers move to `GetAsync` and branch on
`response.StatusCode`:
- `304` → unchanged: empty, no upsert.
- `429` → store cooldown, empty, **no delay**.
- `>= 500` → **throw a retryable exception** so the existing `Polly.Core`
  exponential retry still fires. *Regression guard*: the `GetAsync` switch means a
  5xx is no longer an `HttpRequestException`, so the current
  `Handle<HttpRequestException>` predicate would silently stop retrying 5xx — fix
  by handling `>= 500` explicitly (throw retryable, or typed
  `HandleResult(r => r.StatusCode >= 500)`), keeping `Polly.Core`.
- `200` → parse + best-effort upsert + clear cooldown.

### Schema mechanism (decided: init-db.sql + document recreate-volume)
`source_cache` DDL appended to `docker/init-db.sql`, mirroring `articles`. No
startup schema-ensure. Dev note: a persistent `pgdata` volume won't re-run
`init-db.sql`, so the volume must be recreated to create `source_cache`. The
integration test creates its own copy with `CREATE TABLE IF NOT EXISTS`.

## Design (what changes)

### New abstraction — `NetJournal.Shared`
- `Domain/ValueObjects/SourceCacheEntry.cs` —
  `record SourceCacheEntry(string SourceUrl, string? ETag, DateTime? LastModified, DateTime? NextAttemptAtUtc)`.
- `Infrastructure/Repositories/ISourceCacheRepository.cs` —
  `Task<SourceCacheEntry?> GetAsync(string sourceUrl, CancellationToken ct)` and
  `Task UpsertAsync(SourceCacheEntry entry, CancellationToken ct)`.
- `Infrastructure/Repositories/PostgresSourceCache.cs` — the **only** file that may
  `using Npgsql;` for this. Get + **idempotent upsert** (`ON CONFLICT (source_url)
  DO UPDATE`) on `source_cache`. Registered in `Program.cs` alongside
  `IArticleRepository`.

### Migration — table `source_cache` (in `docker/init-db.sql`)
```sql
CREATE TABLE IF NOT EXISTS source_cache (
    source_url     TEXT        PRIMARY KEY,
    etag           TEXT,
    last_modified  TIMESTAMPTZ,
    next_attempt_at TIMESTAMPTZ,            -- cooldown until; NULL = eligible now
    updated_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);
```

### Shared HTTP+state helper — `Infrastructure/Sources/`
The HTTP + state concerns (conditional GET, 304 skip, 429 cooldown, 5xx retry,
etag/cooldown upsert, per-instance HttpClient + User-Agent) are **shared** so they
are not triplicated across `RssReader`/`ApiReader`/`Scraper`, which differ only in
**parsing** (XML / JSON / HTML). Extract a shared helper/base; each reader keeps
its own parse. Builder picks the exact seam. `HttpClient` becomes **per-instance**
created with the injected `Collector:UserAgent` (replacing the current
`static`-per-class client).

Per source, at `FetchAsync` start:
1. Read `ISourceCacheRepository.GetAsync(config.Url)`. If
   `entry?.NextAttemptAtUtc > now` → **skip** (log "cooldown until {T}"), empty.
2. Build the request; if entry has `ETag`/`Last-Modified`, set
   `If-None-Match` / `If-Modified-Since`.
3. `GetAsync` and branch as in *Retry-After reachability* above. Upsert is
   **best-effort** (swallow+log on failure) so a cache/DB blip never drops
   freshly-parsed articles; cost is one redundant re-poll.
4. **Garbage / oversized `Retry-After` (builder call):** unparseable/absent →
   exponential fallback, **no** persistent cooldown; parseable-but-huge → **cap at
   the poll interval** then store (guards malformed headers without shortening a
   legitimate server delay).

### Handler — parallel per-source pipeline
`CollectArticlesHandler`:
- Replace the sequential `foreach` with a **bounded fan-out**:
  `SemaphoreSlim(maxParallel = config Collector:MaxParallelSources, default 2)` (or
  `Parallel.ForEachAsync(... MaxDegreeOfParallelism)`).
- Each source task runs the **full isolated pipeline**:
  `var articles = reader.FetchAsync(perSourceCap, ct)`
  → `var newArticles = repo.InsertUniqueAsync(articles, ct)`
  → `foreach newArticle: publish new ArticleCollected(id)`
  → (source_cache upsert already done inside `FetchAsync`).
- Each task wraps its own body in `try/catch` for non-`OperationCanceledException`
  (swallow + log, isolation). Cancellation propagates.
- **`MaxArticlesPerCycle`** is passed as the **per-source** cap
  (`perSourceCap = command.MaxArticles`); the cross-source total is unbounded.
- `CollectResult.Retrieved`/`New` aggregate across tasks (thread-safe counters,
  e.g. `Interlocked`/`ConcurrentBag`).

### User-Agent
`Program.cs` reads `Collector:UserAgent` (default
`NetJournal-Collector/1.0 (+mailto:bbedis@gmail.com)`), passes it to each reader
builder, which creates the per-instance `HttpClient` with it. Remove the hard-coded
`NetJournal-Collector/1.0` literals.

### Jitter
`Scraper.FetchAsync`: small random delay (`Task.Delay(Uniform(2..5s), ct)`) before
the HTML GET. Low value; kept light.

### Sources added to `appsettings.Development.json` (`Collector:Sources`,
live-verified `200` on 2026-11-18)

| Name | Type | Url |
|---|---|---|
| Le Monde Économie | rss | `https://www.lemonde.fr/economie/rss_full.xml` |
| BFM Business Économie | rss | `https://www.bfmtv.com/rss/economie/` |
| France Info Économie | rss | `https://www.francetvinfo.fr/economie.rss` |
| France Info À la une | rss | `https://www.francetvinfo.fr/titres.rss` |
| CNBC Finance | rss | `https://search.cnbc.com/rs/search/combinedcms/view.xml?partnerId=wrss01&id=10000664` |
| Yahoo Finance (per-ticker template) | rss | `https://feeds.finance.yahoo.com/rss/2.0/headline?s=AAPL&region=US&lang=en-US` |
| FT Home | rss | `https://www.ft.com/rss/home` |
| Investing.com FR | rss | `https://fr.investing.com/rss/news.rss` |

Excluded: Les Échos (`403`), GDELT (indeterminate), Alpha Vantage / Finnhub
(needs key).

### New / changed config keys (`appsettings.Development.json`, `Collector:`)
- `MaxParallelSources` (int, default **2**) — global parallel cap.
- `UserAgent` (string, default `NetJournal-Collector/1.0 (+mailto:bbedis@gmail.com)`).

## Tests (xUnit + NSubstitute + FluentAssertions; fakes only in tests)
- **304** → reader empty, `UpsertAsync` **not** called, source publishes nothing.
- **200** → parsed; best-effort upsert new `ETag`/`Last-Modified` +
  `next_attempt_at = NULL`; a failing upsert is swallowed+logged, articles still
  published.
- **429 + `Retry-After`** → upsert sets `next_attempt_at = now + delta`; the cycle
  **does not** delay (no `Task.Delay` in the path).
- **cooldown active** (`now < next_attempt_at`) → source skipped, no fetch, logged.
- **garbage/oversized `Retry-After`** → capped value stored; unparseable → no
  cooldown, exponential fallback.
- **5xx** → still retried by the pipeline (regression guard vs the `GetAsync`
  switch).
- **Parallel isolation** → one source's 429/DB failure does not abort, delay, or
  block another source's fetch→insert→publish (fan-out with a failing source).
- **Global cap honored** → at most `MaxParallelSources` source tasks run
  concurrently (assert via a counting gate / delayed fakes).
- **`source_cache` upsert idempotent** → concurrent upserts of the same row don't
  error (`ON CONFLICT DO UPDATE`).
- `User-Agent` from config is injected into the request.
- `PostgresSourceCache` get/upsert — integration test in
  `NetJournal.Shared.Integration.Tests` (no `NetJournal.Collector.Integration.Tests`
  exists), creating `source_cache` with `CREATE TABLE IF NOT EXISTS`.
- 304/429/5xx paths tested with an injectable `HttpMessageHandler` fake
  (precedent: Annotator's `HtmlArticleBodyFetcher` + `StubHandler`); no live
  network.

## Left to the builder
- Exact seam for the shared HTTP+state helper (base class vs `ConditionalFetch`)
  and the 429/5xx handling so it stays testable without a live server.
- Parallel primitive: `SemaphoreSlim`+`Task.WhenAll` vs `Parallel.ForEachAsync`
  (`MaxDegreeOfParallelism`) — pick the one that keeps per-task isolation +
  `CollectResult` aggregation cleanest.
- Jitter range/flag — configurable or hard-code 2–5s.
- `If-Modified-Since` in addition to `If-None-Match` (both when the cache has
  both, per RFC; ETag-only when the server uses ETags).
- `Retry-After` max-cap value + where it's configured (default = poll interval).
- Confirm `MaxArticlesPerCycle` → per-source cap semantics is acceptable (total
  no longer bounded at 2000).
