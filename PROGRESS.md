# NetJournal Progress Report

**Last Updated:** 2027-01-01  
**Status:** **433 backend tests / 0 failures** (13 suites, re-run 2027-01-01); frontend unit
tests re-run: **netjournal-app 205/0**, **market-admin 69/0** (not re-run). Realtime
notifications shipped: a batch id end-to-end, a batch-completion check with two firing
points, the Search API's news hub, and the app's "N new articles" banner + market toast.
See the 2027-01-01 section below.

---

## 2027-01-01 — Realtime notifications: batch id end-to-end, news hub, app banner

### What the reader sees

A collector cycle stamps one `Guid` (`articles.batch_id`) on every row it inserts. The batch
is *done* when no row of it is still `pending_annotation`/`annotated`; that last transition is
observed either by the Indexer (row → `indexed`) or by the Annotator (row → `failed`/`skipped`,
terminal), and **both** run one shared helper (`BatchCompletion.NotifyIfCompleteAsync`, shaped
like `MarketChanges.NotifyAsync` — best-effort, never fails the preceding work). When done, it
publishes `ArticlesBatchIndexed(BatchId, TotalCount)` where `TotalCount` is the batch's
successes only — annotated + indexed, failures excluded (revised 2027-01-01; originally every
treated row, 5 indexed + 5 failed of 10 → "10"). The Search API — which
gained the RabbitMQ leg it deliberately did not have, a recorded decision reversal (SPEC
§4.3) — hosts `NewsHub` at `/hubs/news` and pushes one event `articles:new` (`{batchId, count}`,
fixed lowercase keys). `netjournal-app` listens on both hubs through one `RealtimeService`:
the news leg accumulates a non-blocking "N new articles" banner (**Go home** — navigates to
`/search`, or re-runs the current query in place via a new `SearchStateService.requestRefresh()`
tick — or dismiss; it never interrupts a search in progress), and the market leg silently
reloads the Markets page's board + AI-article brick with a "market data updated" notice that
stays until dismissed and stacks above the articles banner when both are pending (revised
2027-01-01 from a ~4 s auto-dismiss toast). A rare double-fire (both processes see the last
transition) is deduped client-side on
the batch id.

### Files

Schema (`docker/init-db.sql` + the byte-identical `k8s/10-postgres.yaml` mirror):
`batch_id UUID` + `idx_articles_batch (batch_id, status)`. Backend: `Article.BatchId`
(optional positional — the five direct `new Article(...)` sites keep compiling),
`ArticlesBatchIndexed`, `IArticleQuery.CountBatchAsync` + `PostgresArticleRepository`
(temp-table DDL, Binary COPY, merge SQL, `ArticleRow`, `MapFrom`), `BatchCompletion`,
Collector stamping, Annotator terminal paths, Indexer post-`indexed`, Search `NewsHub` +
`ArticlesBatchIndexedConsumer` + `Program.cs` wiring (no csproj change — MassTransit arrives
transitively via Shared, the Indexer's shape). Frontend: `@microsoft/signalr` ^11.0.0,
`RealtimeService`, `NewArticlesBannerComponent`, Markets toast, `SearchStateService` tick +
search-component effect, `AppComponent` connect at boot.

### Tests

13 new backend tests (Shared.Unit `BatchCompletion` ×6, Collector batch stamping ×1,
Annotator completion ×2, Indexer completion ×2, Search consumer ×2) and 16 new frontend
tests (`realtime.service.spec.ts` ×10, banner ×6). Suite re-runs: backend **13 suites / 433 /
0 failures**; netjournal-app **205 / 0** (189 before). Two implementation findings worth
keeping:
`IClientProxy`'s single interface member is `SendCoreAsync` — `SendAsync` is a
`ClientProxyExtensions` extension whose argument matchers mis-bind against the forwarding
call (NSubstitute asserts through `SendCoreAsync`); and the app's test runner has no
ProxyZone and no `jasmine.createSpy`, so specs use `vi.fn()`/`vi.spyOn` and
`fixture.detectChanges()` to flush effects.

### Known limits

- Batches recovered by `IndexReconciler` (Indexer was down when their rows were annotated)
  never run the completion check — the reconciler re-indexes but does not notify.
- A persistent pgdata volume does not re-run `init-db.sql`: recreate it
  (`docker compose down -v && up`) to materialize `batch_id`.
- `batch_id` is deliberately not in the OpenSearch document — the app never reads it from
  search results; the column lives in Postgres only.
- Provider/instrument CRUD does not broadcast `market:changed` (SPEC gap 33) — agreed TODO,
  low priority, not in this change.

---

## 2026-12-31 (second entry) — UTC timestamps carry their marker; SPEC re-audited

### The "1 hour ago" fresh article

The API served `CollectedAt`/`CreatedAt`/`PublishedAt`/`UpdatedAt` as naive numbers
(`2026-12-31T19:05:59`, no offset): STJ serialises a `Unspecified` DateTime without a marker,
so the browser re-read it as client-local time — on a UTC+1 client a minutes-old article
showed "1 hour ago". `SearchRepository.MapToArticle` now relabels the four timestamps to
`DateTimeKind.Utc` (`SpecifyKind` relabels; it does not shift the number — the stored value
is already UTC, the containers run on a UTC clock), so the JSON carries the `Z`. Regression
test: `SearchRepositoryTimestampTests` — asserts Kind on all four, unchanged ticks, and the
`Z` in the serialised form. Suite re-run: 13 suites / 420 tests / 0 failures.

### SPEC re-audit (read, not run)

`SPEC.md` corrected against the code: the SignalR hub and the five market article routes were
missing from §3.1/§3.2 entirely; §4.5's "Market talks to Postgres only" was wrong (the API has
a RabbitMQ leg feeding the hub); §2 counted three Market projects (now four) and two images
(now three) and ten production projects (now eleven); §3.5 said eight `WebApplication`
services (now nine); §4.4 missed the markets routes and carried a stale test count; gap 26's
"pass result" leg no longer exists. Verification notes in §6.

---

## 2026-12-31 — Sparcero currency fix; admin review queue by topic; search pager

### The +9913 % HSBA.L row: the root cause was two bugs, not one

The board showed HSBA.L at 1,217.00 / **+9913.16 %**. Scaling the Sparcero GBP root ×100
(pence vs pounds — verified live: HSBA.L 12.1541 from sparcero vs 1215.4 from eodhd on the
same day) was necessary but **not sufficient**. Probing the live API found the deeper cause:
**one ISIN's `/cgi/eod/` answer carries several currency roots** — HSBA.L (GB0005405286) came
back GBP + EUR + HKD + USD, AZN.L (GB0009895292) GBP + EUR + SEK. Each root is the same
instrument quoted in another currency. The backfill merge keys by **date only**, so whichever
root enumerated first won each date — producing per-day unit/currency mixing *inside one
series* (AZN 09-26 = 11000 GBP-scaled vs 09-29 = 127.075 EUR-unscaled; HSBA 10-01 = 1050.8
GBP vs 10-02 = 12.12 EUR).

**Fix (`SparceroDataProvider`):** keep only the venue's home-currency root, via a
`VenueHomeCurrency` MIC map (XLON→GBP, XPAR/XETR/XMIL/BMEX/XAMS→EUR, **XCSE→DKK** —
Copenhagen, verified live on NOVO-B.CO, not EUR). Foreign roots are dropped at the source so
the date-keyed merge never sees them. The GBP ×100 pence scaling and the skip-malformed-day
behaviour stay. A MIC not in the map keeps no line at all — the chain falls through to the
next provider (noted in code as a shortcut).

**Re-backfill + verification:** exit 0, 52 instruments, 65 665 quotes (status `partial` from
pre-existing fmp "does not support historical quotes" errors — not sparcero). Full-series
anomaly scan: max day-move RR.L 23.68 % (a genuine 2023 yahoo move), AZN 11.21 %, BARC 9.09 %,
HSBA 8.87 %, SHEL 8.50 % — **no ~100× cliffs**. Boundary windows continuous in pence
(HSBA 1025.2→1038.8→1040→1045→1050.8→1043.6→1059.49). Playwright on the live board:
HSBA.L **1,215.60 / −0.12 %**, AZN.L 13,874 / +0.14 %, BARC.L 408.60, RR.L 1,478, SHEL.L
3,924; other sparcero names correct (ASML.AS 1,290.20 EUR, NOVO-B.CO 283.20 DKK).

### Admin console: review queue by topic + the stale "Regenerating" note

The queue was one row per (topic, language); the EN and FR notes of a subject were read in
separate rows and dialogs, hiding translation drift. Now **one row per topic**: EN and FR
columns side by side, the session's **move** next to the title (a unit mismatch like the
+9913 % row above is now visible at a glance), and the edit dialog edits both languages
together. Regenerate fans out: one POST per language (`forkJoin`) → one
`MarketArticleRequested` per language on the queue → one SignalR push each.

Second bug found while verifying: the **"Regenerating …" note never cleared when the rewrite
landed** — it was only replaced by the next regenerate or an error, so the queue kept claiming
a pass was running after it finished (the ASML.AS:2026-12-22 rewrite had in fact completed:
`regenerating_at` NULL, both drafts rewritten 17:04/17:05 UTC, bodies present). `load()` now
drops the note once `inFlight()` reaches 0; error notes (which never start with "Regenerating")
survive.

### netjournal-app: search pager + favicons

Search results are paged: clamped `goToPage` (a stale page number from a shrunken result set
cannot request an empty page), the page resets to 1 on any filter change, and the page label
is kept in the DOM for `aria-live` screen readers. Site favicons added (`public/`, served via
the `angular.json` assets glob).

**Tests (re-run 2026-12-31):** market-admin **69/0**, netjournal-app **189/0**; backend
suite re-run — see the header. One new backend test locks the foreign-root drop
(`Sparcero_ForeignCurrencyRoots_Dropped_OnlyVenueHomeCurrencyKept`).

---

## 2026-12-28 — Sparcero integrated: the European primary is live

`SparceroDataProvider` (new wrapper, `Infrastructure/Market/Providers/`) + factory case +
seed rows, applied to the running dev volume. Sparcero's MiFID II API answers with
**~15-minute delayed EU/UK prices, 50,000 requests/day free** (read off the live
`x-ratelimit` headers and the dashboard — 8 of 50,000 used at integration time, not the
docs). It identifies instruments by **ISIN + operating MIC**, so `provider_symbol` is
`MIC:ISIN` (e.g. `XPAR:FR0000131104` for BNP Paribas) — every ISIN was resolved live the
same day via `mapper.sparcero.com` (ticker+MIC → ISIN, unambiguous), never from memory.

**Sparcero is the PRIMARY source (position 0) for the 23 EU/UK equities it covers; Yahoo
is the fallback (position 1); EODHD stays third (position 2) for the five that carry it**
(MC.PA, TTE.PA, SAP.DE, HSBA.L, RR.L — ASML.AS never had an EODHD row). The promotion also
flipped `market_instrument.provider_id` (the documented position-0 entry) from yahoo to
sparcero for those 23, so the admin console shows the right primary. A position-swap UPDATE
collided mid-statement (yahoo 0→1 while sparcero was still at 1), so the seed re-orders by
**delete-then-reinsert** scoped to the promoted instruments — `DELETE 51` / `INSERT 0 51`,
verified `position-0 ≠ sparcero` count = 0. **Not covered:** indices (sparcero is equities
only) and Switzerland (UBSG.SW/NESN.SW/NOVN.SW stay yahoo-only — no CH venues).
Rolls-Royce's XLON listing is `RR/` (2025 rebrand) — the ticker lookup 404s on the slash,
so its ISIN came via `/isin/GB00B63H8491` and the listing was confirmed on XLON; Sanofi vs
Santander (`SAN` on two exchanges) disambiguated by MIC.

**The incomplete-bar guard:** Sparcero's 15-min delay means today's bar carries
`"incomplete": true` for a while *after* the session gate opens — storing it would persist
an intraday print as the close, the exact bug the gate exists to prevent. The quote path
walks newest-first and skips incomplete bars (7-day lookback); history keeps every bar as
returned. Verified live: Yahoo and Sparcero agree to the cent on BNP.PA for every completed
day (12-22 93.99, 12-23 95.30, 12-24 95.51) and on TTE.PA (12-24 78.89).

**Attribution (license condition, free plan):** "Market data by Sparcero" must be visible
wherever this data is displayed. **The market-admin frontend does not show it yet** — that
is an open follow-up, not shipped here.

Seed applied to the live volume (provider row + 51 promoted chain rows + provider_id flip,
all confirmed by query); market-collect image rebuilt and recreated earlier this session
(healthy; the chain promotion is a DB-only change the worker re-reads each run, so no
second rebuild). 8 new unit tests (skip-incomplete, only-incomplete throws, empty root,
missing key, bad symbol, 429 retry-after, history ascending, history keeps incomplete) —
full suite 400/0.

---

## 2026-12-28 — European expansion: universe 27 → 52 (banks, indices, blue chips)

Data-only change to `docker/seed-market.sql`; no code moved. Two batches, 25 instruments.
Batch 1 (9): BNP Paribas (`BNP.PA`), Société Générale (`GLE.PA`), Deutsche Bank (`DBK.DE`),
Banco Santander (`SAN.MC`), UBS Group (`UBSG.SW`), EURO STOXX 50 (`^STOXX50E`), FTSE MIB
(`FTSEMIB.MI`), IBEX 35 (`^IBEX`), AEX (`^AEX`). Batch 2 (16): Barclays (`BARC.L`),
Crédit Agricole (`ACA.PA`), Intesa Sanpaolo (`ISP.MI`), UniCredit (`UCG.MI`), BBVA
(`BBVA.MC`), Siemens (`SIE.DE`), Airbus (`AIR.PA`), AstraZeneca (`AZN.L`), Novo Nordisk
(`NOVO-B.CO`), Shell (`SHEL.L`), Schneider Electric (`SU.PA`), Sanofi (`SAN.PA`), Hermès
(`RMS.PA`), Swiss Market Index (`^SSMI`), FTSE 250 (`^FTMC`), OMX Copenhagen 25
(`^OMXC25`). Every symbol was verified live on Yahoo the same day before seeding (HTTP 200
+ a closing price); spellings that 404'd were NOT seeded: `IBEX.MC` (the IBEX 35 is
`^IBEX`), `ING.AS`, `^SX6P`/`^SXXP` (STOXX Europe 600), `^OMX30` (Stockholm). All 25 are
Yahoo-only chains with exchange-session gates. **EODHD fallbacks deliberately deferred:**
its 20/day budget had 15 calls used when batch 2 landed and 404s count against it —
spellings get verified on a fresh quota day, then added as position-1 rows. No other
free-tier provider can cover European equities (Tiingo US+CN with non-US 404s confirmed
live; FMP non-US equities premium; TwelveData US/FX/crypto; Polygon/Alpaca US; Marketstack
100/month deliberately out of daily chains; the AlphaVantage wrapper calls TIME_SERIES_DAILY,
a US-only function). Applied to the running dev volume — 52 instruments / 84 chain rows
confirmed by query. First quotes land after today's European close: the session gate holds
gated instruments while their market is open, and the dev market-collect worker polls every
20 minutes.

---

## 2026-12-27 — Observability: OTel, and health probes on all eight services

Two things shipped together, because the second one is what made the first testable.

**1. Health probes.** Every service — the six workers and the two APIs — is now a
`WebApplication` rather than a generic `Host`, so each serves `GET /health/live` (probes nothing)
and `GET /health/ready` (probes only the dependencies that service actually has). The wiring is
written once in `NetJournal.Shared/Infrastructure/Health/NetJournalObservability.cs` instead of
being copied into eight `Program.cs` files. Every Dockerfile installs `curl` and binds
`ASPNETCORE_URLS=:8080`, because Kestrel otherwise defaults to `:5000` and the probe would target
a port nothing listens on. The dev compose carries 13 healthchecks; **no pipeline service gates on
another's health**, so these exist to make `compose ps` say *unhealthy*, not to order start-up.

**2. Telemetry over OTLP.** `prometheus-net.AspNetCore` was **removed**; metrics now leave over
OTLP to an OTel Collector, which republishes them for Prometheus to scrape and forwards traces to
Jaeger. Grafana reads both. The point of the collector is the indirection: swapping the backend
later is one config file, not eight `Program.cs` edits.

- **Logs are deliberately not wired in.** The log sink stays OpenSearch (Serilog) — two sinks would
  mean two places to look during an incident.
- **Known gap, documented in code and SPEC §3.5:** MassTransit's OTel instrumentation is not
  referenced, so trace context does not survive a publish/consume boundary. Collector → queue →
  Annotator will appear as **two unrelated traces**. Not fixed.

**A real bug this surfaced, and it was mine.** Switching a service from
`Host.CreateApplicationBuilder` to `WebApplication.CreateBuilder` turns **DI scope validation on** in
Development. `RetryAnnotateWorker` had always injected the scoped `MassTransit.IPublishEndpoint`
into a singleton `BackgroundService` — a captive dependency `Host` never checked and
`WebApplication` rejects at start-up, so `annotator-retry` exited(1) with *"Cannot consume scoped
service"*. `CollectWorker` already documented this exact trap and took `IServiceScopeFactory`; the
retry worker never got the same treatment. Fixed by resolving the publisher from a scope per sweep
and passing it into `SweepAsync` as a parameter, which keeps the sweep unit-testable with a
substituted publisher. **The blast radius was exactly one service** — the other `IPublishEndpoint`
users are handlers, resolved scoped through the dispatcher, which is correct.

**Two image choices corrected during this, both after checking rather than assuming:**
`google/cadvisor` is an **abandoned** mirror (newest Docker Hub tag is from 2016) and was dropped
from the plan; `jaegertracing/all-in-one` is **stale** (newest tag 1.76.0, 2025-12-03) — the
maintained image is `jaegertracing/jaeger:2.23.0`.

**One config bug found by actually starting it.** The collector refused to boot with
*"'prometheusexporter.Config' has invalid keys: target_info"* — in 0.167.0 the `target_info` series
is emitted **by default** and the config key was removed. Deleting the block fixed it. This is the
kind of error that only a real `up` produces; the component names had been taken from the registry
README until then.

---

## 2026-12-22 — The source registry moved into the database

`docs/superpowers/specs/2026-12-22-news-source-cadence-{design,plan}.md`. Eight commits, Phases 1-8
of the plan; Phase 9 (an admin console for this registry) is **not started** and is a UI decision
that has not been taken.

**What changed.** The collector's provider/source registry, its scheduling and its quota accounting
were configuration; they are now data.

- `collector_source` (`docker/init-db.sql`) holds the 55 sources; `market_provider` gains
  `cadence_minutes`; `MarketProvider` and its two repositories moved from `NetJournal.Market` into
  `NetJournal.Shared` because **the quota belongs to the API key**, and one key can serve both
  services — two registries would each hold half the truth and neither could close a gate the other
  had already spent.
- `ICollectorSourceRepository` is **read-only, one method**. An admin console is a separate decision;
  widening the interface later is cheap, inventing CRUD nobody calls is not.
- The handler re-reads the registry **every cycle** and builds a reader per row inside a try/catch,
  so a source that cannot be built is logged and skipped rather than fatal.
- **Cadence ≠ quota ≠ usage.** Cadence is a freshness knob; `rate_per_day` is the allowance;
  `market_provider_usage` is what enforces it. The gate sits in `ConditionalFetcher`, **not** in the
  handler — counting in the handler would bill calls the fetcher then skips on cooldown.
- The attempt is counted **before** the request, so a 404 still costs its allowance.

**A real bug found while finishing this, not during it.** `seed-collector.sql` enabled finnhub with a
bare `UPDATE`, but `/docker-entrypoint-initdb.d` runs in *filename* order, so it ran **before**
`seed-market.sql` — the file that creates the finnhub row. On a fresh volume the `UPDATE` matched
zero rows and finnhub stayed a disabled placeholder with NULL limits, while the file's own comment
claimed it was enabled. It looked correct only because it had been applied by hand to a dev database
that already had market seeded. Now an upsert, so both orders converge. **A/B tested** against a
throwaway `postgres:17`: old statement → `enabled = f`, NULL limits; shipped upsert →
`enabled = t / 60 / 60`.

**Phase 8 was wider than the plan said.** The plan scoped it to `docker-compose.e2e.full.yml`. Three
stacks configured sources by env var, and Phase 4 had silently broken all three:

| stack | state before this commit |
|---|---|
| `docker-compose.e2e.full.yml` | 9 sources via `Collector__Sources__*` — unread |
| `docker-compose.collector.real.yml` | the same 9 — unread; this is the **live-strict gate** stack |
| `docker-compose.dev.yml` | mounted **no** collector seed at all → an empty registry on a fresh volume |

All three now mount a seed. The two live stacks share `docker/seed-collector-e2e.sql`: their nine
feeds were byte-identical, so one file serves both and the list cannot drift between them.
`docker-compose.market.e2e.yml` ran no collector and was unaffected. (That file was deleted
2026-12-23 — see "One e2e file" below; its `verify` gate moved into `docker-compose.e2e.full.yml`.)

**Executed, not read:**

- `dotnet test src/backend/` → **9 suites, 335 tests, 0 failures** (Shared.Unit 4, Annotator.Unit 19,
  Search.Unit 53, Market.Unit 122, Annotator.Integration 6, Collector.Unit 67, Shared.Integration 17,
  Search.Integration 9, Market.Integration 38). All nine projects ran; an earlier run had silently
  skipped `Shared.Unit.Tests`.
- Fresh-volume seed applied to a throwaway `postgres:17` → 15 providers, 55 sources, 39 linked,
  **0 dangling FKs**, no init error. The entrypoint runs init scripts with `ON_ERROR_STOP=1`, so a
  clean run also proves every statement executed.
- The finnhub A/B above.
- The three feed-name lists (seed, `collector-real-feeds.spec.ts`,
  `verify-collector-real-feeds.sh`) cross-checked programmatically — they agree.
- The seed applied to the live dev database, and re-applied to confirm idempotency (0 new rows).

**Not verified — stated plainly:**

- **No e2e suite exercises the cadence itself.** The gate is covered by unit tests only; nothing
  proves end-to-end that a source is skipped for cadence reasons.
- The collector has **not** been run against the new registry inside Docker, and the dev stack was
  **not started** for this change.
- `docker compose config` was not re-run on `docker-compose.collector.real.yml`; it was parsed as
  YAML and its service/env shape inspected, which is weaker.
- The published provider limits are **documentation figures, not measurements**. Newsdata's unit is
  *credits* and it is **not verified that one request costs one credit** — hence `rate_per_day =
  NULL` for newsdata in the seed. A wrong allowance is worse than none: the counter would close the
  gate early and look like a dead collector.
- `Collector.Sources` in `appsettings.Development.json` is **dead config** — 55 entries nothing
  reads. Left in place as the provenance the seed was generated from; `docker-compose.dev.yml` says
  plainly not to edit it expecting a change.
- **No e2e suite was run.** The Cypress and Playwright suites were not executed for this change.

---

## 2026-12-21 — Market articles: sources became mandatory

The AI-written market notes were being generated from market data alone. Three defects, all in
`NetJournal.Market`, all found by reading the code rather than by a failing test:

1. **No source was required.** A candidate could be written from quotes with no collected article
   behind it, so the model had nothing to explain the move with. Generation now *requires* at
   least one collected article, and regeneration is **cancelled** (not silently rewritten) when
   none exists — publishing `MarketChanges.Regenerated` so the console refreshes.
2. **The lookup was too narrow and had no fallback.** It searched the instrument's full legal name
   ("Apple Inc.") against titles only. It now searches a distinctive token then the symbol, against
   **title or annotation tag**, within a 3-day window of the quote date, falling back to GDELT
   (free, key-less) behind the `INewsSource` abstraction when the local corpus is empty.
3. **The prompt never asked for the cause.** The required sections were *what moved → context →
   to watch → limits*; there was no section for an explanation, the causation rule banned causes
   outright, and both provenance lines told the model its only source was quotes while the context
   block was simultaneously handing it news. Added a **"Ce qui l'explique / What explains it"**
   section, made causation *attributed* rather than banned (a cause may be stated only when a
   source states it, naming it), and corrected both provenance lines.

Two bugs surfaced while testing this, neither visible to a unit test:

- **`42P08: could not determine data type of parameter`** — the new window filter put a possibly-null
  parameter into `@Since IS NULL OR …`, which Postgres cannot type. Fixed by following the file's own
  convention (`GetByStatusAsync`): two SQL variants chosen in C#. Caught only by a new Testcontainers
  test, which also pins the PascalCase `metadata->'Tags'` key that `AnnotateHandler` serializes.
- **GDELT timestamps were an hour off** on a CET host — `DateTimeStyles.AssumeUniversal` alone returns a
  *local-kind* `DateTime` (12:00Z became 13:00). Fixed with `AdjustToUniversal`.

**Verified:** `dotnet test src/backend/` → 321 tests, 0 failures. `npm run test:unit` → 120, 0 failures.
Market image rebuilt and all containers up on it.

| Suite | Tests | Result |
|---|---|---|
| Shared.Unit | 4 | ✅ |
| Shared.Integration | 12 | ✅ |
| Annotator.Unit | 19 | ✅ |
| Annotator.Integration | 6 | ✅ |
| Search.Unit | 53 | ✅ |
| Search.Integration | 9 | ✅ |
| Collector.Unit | 58 | ✅ |
| Market.Unit | 122 | ✅ |
| Market.Integration | 38 | ✅ |
| **Backend total** | **321** | **0 failures** |
| Frontend unit (Vitest, 9 files) | 120 | ✅ |

**Not verified:** no article has been regenerated end-to-end since these changes, so the new
"explains it" section has not been seen in real output. GDELT has never been called live.

---

## ✅ Resolved Issues (This Session)

### 1. Cypress E2E Tooling Block
**Status:** RESOLVED  
**Verified:** 2026-12-17

- **Issue:** Cypress 16 + Node 22 webpack-preprocessor failed with `UnhandledSchemeError` on `node:string_decoder`/`node:os`/`node:process`
- **Root Cause:** `import 'cypress'` in support file caused webpack to bundle cypress package entry, pulling Node core modules that webpack 5 cannot polyfill
- **Fix:** Replaced `import 'cypress'` with `/// <reference types="cypress" />` in `cypress/support/e2e.ts`
- **Verification:**
  - All 15 Cypress E2E tests pass (article-detail: 5, search: 10)
  - Cypress 16.3.0 + Node v22.18.0 working
  - Specs use `cy.intercept` to mock API calls (no backend needed, only Angular dev server on :4200)

### 2. Empty OpenSearch Facets (Index-Side Casing Bug)
**Status:** RESOLVED  
**Verified:** 2026-12-17

- **Issue:** Facets empty in OpenSearch despite rich DB metadata (`fac_companies`=0 buckets)
- **Root Cause:** `SearchRepository.IndexAsync` read metadata keys in lowercase via case-sensitive `JsonElement.TryGetProperty`, but `AnnotateHandler` writes Postgres `metadata` via `JsonSerializer.Serialize` = **PascalCase** (`Companies`, `Persons`, etc.)
- **Fix:** Case-tolerant `TryGetProp` method in `SearchRepository.cs:218` scans properties case-insensitively
- **Verification:**
  - Regression test `IndexAsync_ShouldPopulateFacets_FromPascalCaseDbMetadata` passes
  - Live OpenSearch: 7 annotated articles, facets populate correctly
  - `fac_companies` aggregation returns 10 buckets (Bloomberg, Google, Microsoft, Anthropic, Meta, Al Jazeera, Reuters, Investing.com, 10tv.com, Multiple)
  - Countries and tags facets also populated

---

## ✅ Test Suite Status

⚠️ **Superseded 2026-12-22** — the table below is the 2026-12-17 snapshot and is stale (it predates
the news reader, the market-admin work, the 2026-12-21 market-article changes and the 2026-12-22
source-registry move). Current counts: **335 backend tests, 0 failures** across 9 suites —
per-project breakdown in the 2026-12-22 section at the top of this file.

### Backend (.NET)
**Total: 183 tests, all green** (verified 2026-12-17)

| Test Project | Count | Status |
|--------------|-------|--------|
| NetJournal.Annotator.Unit.Tests | 19 | ✅ Pass |
| NetJournal.Market.Unit.Tests | 57 | ✅ Pass |
| NetJournal.Collector.Unit.Tests | 50 | ✅ Pass |
| NetJournal.Shared.Integration.Tests | 11 | ✅ Pass |
| NetJournal.Search.Integration.Tests | 9 | ✅ Pass (includes casing fix regression test) |
| NetJournal.Market.Integration.Tests | 31 | ✅ Pass |
| NetJournal.Annotator.Integration.Tests | 6 | ✅ Pass |

**Command:** `dotnet test src/backend/ --nologo`  
**Exit Code:** 0

### Frontend (Cypress E2E)
**Total: 15 tests, all green** (verified 2026-12-17)

| Spec | Count | Status |
|------|-------|--------|
| article-detail.cy.ts | 5 | ✅ Pass |
| search.cy.ts | 10 | ✅ Pass |

**Command:** `npm run cypress:run`  
**Exit Code:** 0

---

## ✅ Current Runtime State

### Docker E2E Stack
**Status:** All 7 containers healthy (verified 2026-12-17)

```
netjournal-postgres-1      postgres:17                    healthy
netjournal-opensearch-1    opensearchproject/opensearch:2.17.0  healthy
netjournal-rabbitmq-1      rabbitmq:3.13-management       healthy
netjournal-collector-1     ghcr.io/bbedis/netjournal-collector:latest  running
netjournal-annotator-1     ghcr.io/bbedis/netjournal-annotator:latest  running
netjournal-search-1        ghcr.io/bbedis/netjournal-search:latest     healthy
netjournal-frontend-1      ghcr.io/bbedis/netjournal-frontend:latest   healthy
```

**Command:** `docker compose -f docker-compose.e2e.full.yml up -d --build`

### LM Studio
**Status:** Running on localhost:1234  
**Model:** gpt-oss-20b (OpenAI-compatible)  
**Verification:** `curl http://localhost:1234/v1/models` returns model list

### Angular Dev Server
**Status:** Running on localhost:4200  
**Purpose:** Cypress E2E tests (specs use `cy.intercept` to mock API)

---

## 📊 Recent Work (Last 2 Weeks)

### Market Intelligence Service (Commits 8a98e43, 254c83d, f4ce213, 75c62ab)
- **Feature:** Market intelligence service with collection, fallback chains, review API
- **Infrastructure:** Fixed feeds, market keys, image pins, dev stack
- **K8s:** Mirrored two missing market tables in postgres DDL
- **Docs:** Design + implementation plan (SDD steps 1-2)
- **Tests:** 88 tests (57 unit + 31 integration) all green

### Date Drilldown (Previous Session)
- **Feature:** Year → month → day cascade in search facets
- **Tests:** All Cypress specs green (including date drilldown tests)
- **Status:** Complete and verified

---

## 🔍 Verification Evidence

### OpenSearch Facets (Live Query)
```bash
docker compose -f docker-compose.e2e.full.yml exec opensearch \
  curl -s -X POST "http://localhost:9200/netjournal-articles/_search" \
  -H "Content-Type: application/json" \
  -d '{"size":0,"aggs":{"fac_companies":{"terms":{"field":"metadata.companies.keyword"}}}}'
```

**Result:** 10 company buckets from 7 articles ✅

### Database State
```sql
SELECT COUNT(*) as total, COUNT(metadata) as with_metadata 
FROM articles WHERE status = 'annotated';
```

**Result:** 7 total, 7 with metadata ✅

### Cypress E2E Run
```bash
npm run cypress:run
```

**Result:** 15/15 tests pass, exit code 0 ✅

---

## 📝 Notes

- **K8s vs Docker Compose:** K8s manifests exist but are aspirational; Docker Compose is the only runtime exercised (no cluster ever contacted)
- **E2E-full Simulation:** Uses real services + real LLM (LM Studio), no mocks/fixtures
- **Cypress Specs:** Mock API calls via `cy.intercept`, only need Angular dev server running
- **Memory Updated:** All resolved items documented in auto-memory with verification dates

---

## 🎯 Next Steps

⚠️ **Superseded 2026-12-20** — there is now one red unit test and unwired news providers.
Read the "News / Article Providers (2026-12-20)" section at the bottom first.

Enhancements from the earlier session:
- Load testing for 2000-article scale (Sprint 6 plan)
- LLM caching optimization (Sprint 6 plan)
- Advanced rate limiting (Sprint 6 plan)
- K8s production deployment (if cluster becomes available)

---

**Document maintained by:** Claude Code  
**Verification method:** Live queries + test execution (not theoretical)
---

## 🆕 Market Intelligence Progress (2026-12-17 Session)

### ✅ Market Dev Stack Running
- **Stack:** `docker-compose.market.dev.yml` — postgres + market-api + market-collect
  **(deleted 2026-12-20 — market is part of NetJournal, not a separate stack; those three
  services now live in `docker-compose.dev.yml` and `docker-compose.e2e.full.yml`)**
- **Status:** All containers healthy
- **Scheduler:** Market collect every 20 minutes (in-process interval, same pattern as Collector)
- **API:** Responding on :5001 with 11 providers (6 enabled, 5 disabled)
- **Database:** 24 quotes collected, 1 run completed, 27 instruments with data

### ✅ T5.4 LM Studio Spike — Attempted
- **Result:** 0 candidates generated
- **Reason:** No instrument moved >= 2% today (need 2+ days of data for % change calculation)
- **Code status:** Works correctly — checked for candidates, found none (expected with 1 day of data)
- **Next:** Will generate articles when we have 2+ days of historical data

### ✅ Phase 6 Admin App — Scaffolded
- **Location:** `src/frontend/netjournal-market-admin/`
- **Framework:** Angular 21 (scaffolded with `npx @angular/cli@21 new`)
- **Structure created:**
  - Core service: `MarketApiService` with full API client
  - Routes: lazy-loaded for all features (dashboard, providers, instruments, quotes, runs, articles)
  - Dashboard component: basic stats display
  - Environment configs: dev (localhost:5001) and prod
  - Vitest config: copied from netjournal-app with aliases
- **Status:** Structure ready, npm install pending (known npm bug, workaround documented)
- **Design:** Using design-taste-frontend skill for professional UI (not AI-generated looking)

### 📋 Next Steps
1. ~~Fix npm install~~ — done (yarn)
2. ~~Install Angular Material~~ — done
3. ~~Create feature components~~ — done 2026-12-17 (providers, instruments, quotes, runs, articles)
4. ~~Add error interceptor~~ — done 2026-12-17 (copied from netjournal-app)
5. ~~Write Vitest specs~~ — done 2026-12-17: **8 files / 26 tests green** via `npm run test:unit`
6. **Test locally** — `npm start` should open admin UI (not yet done)
7. **Backend gaps** (CKEDITOR_SETUP.md steps 4-5): `PUT /api/market/articles/{id}` +
   DOCX/PDF export endpoint (FluentDocx `FromHtml` → `Save`/`SavePdf`) — Save in the
   admin UI 404s until the PUT lands. DOCX/PDF export is **client-side** (netjournal-app),
   out of market-admin scope (user decision 2026-12-18)
8. **T8.5 done 2026-12-17**: EODHD symbols verified live except `FTSE.INDX` (zero rows,
   free tier) — EODHD dropped from the `^FTSE` chain (seed + live dev DB)
9. ~~Intraday-close bug~~ — **fixed 2026-12-18**: per-instrument market hours
   (`market_tz`/`market_close` on market_instrument, seed-managed, excluded from the admin
   UPDATE). Collect gate skips instruments whose session is not final (close + 15 min
   publish lag, `Market:EodPublishLagMinutes`) and anchors `next_attempt_at` to the next
   ready instant instead of a blind +24h. Verified live: 10:51 UTC run fetched 3 (Asia,
   sessions final), skipped 20 (Europe/US still open), re-armed to 16:45/21:15 UTC.
   14 intraday-contaminated 12-18 rows deleted, Asia rows re-fetched (identical values —
   they were post-close), Europe/US re-fetch after close. Tests: 61 unit + 32 integration
   green. XAU/XAG/BZ.F/CL.F left ungated (ECB reference is idempotent; CME settlement
   times unverified).
10. ~~Articles edit modal~~ — **done 2026-12-18**: Edit on the review card opens a dialog
    (CKEditor Edit tab + Preview tab). Save still 404s until the backend PUT lands (item 7)
11. **T5.4 spike** — next: run market-articles against LM Studio (2+ days of data now
    exist: 2026-12-15 → 12-18), user review before any scheduled run

### 📊 Current Market Data State
- **Providers:** 11 total (6 enabled: alphavantage, eodhd, fmp, frankfurter, marketstack, tiingo, twelvedata, yahoo)
- **Instruments:** 27 with quotes collected today
- **Quotes:** 24 collected in first run
- **Articles:** 0 (waiting for 2+ days of data for % change calculation)

### 🔧 Dev Environment
- **Market API:** http://localhost:5001
- **Market Postgres:** localhost:5433 (separate from main dev :5432)
- **LM Studio:** http://localhost:1234 (gpt-oss-20b)
- **Angular dev server:** Will run on :4200 (or next available)

---

**Session completed:** 2026-12-17 09:00 UTC  
**Focus:** Market dev stack + T5.4 spike + Phase 6 admin scaffold  
**Blockers:** None (npm install issue has workaround)

---

# 📰 News / Article Providers (2026-12-20 session)

**Goal (user):** the collector must collect articles for general knowledge, not only finance or
ticker queries — both ticker-scoped (`symbols=AAPL,TSLA`) and any-subject querying — so the LLM has
enough sourced material to write long articles.

## ✅ Verified live against the real APIs (2026-12-20)

Every field name below was read off a **live response**, not a docs page.

| Provider | Free tier | Array path | Title | Date | Body | Url | Source |
|---|---|---|---|---|---|---|---|
| Marketaux | ✅ | `data` | `title` | `published_at` (ISO-8601) | `snippet` (161 ch) / `description` (156) | `url` | `source` |
| Finnhub | ✅ | **root array** (249 items) | `headline` | `datetime` (**unix seconds**) | `summary` | `url` | `source` |
| Guardian | ✅ | `response.results` | `webTitle` | `webPublicationDate` (ISO-8601) | **`fields.body` (3630–4137 ch)** | `webUrl` | — |
| NewsData.io | ✅ | `results` | `title` | `pubDate` (`YYYY-MM-DD HH:MM:SS`) | `description` (415) | `link` | `source_name` |

**Two providers were dropped, with reasons (not guessed around):**

- **Alpha Vantage** — the supplied key is valid (`GLOBAL_QUOTE` for AAPL returns a full quote) but
  `NEWS_SENTIMENT` answers `{"Information": "…This is a premium endpoint…"}`. On a free key there is
  nothing to parse. Blocked by the plan, not by an unknown shape.
- **GDELT** — this IP was rate-limited on three attempts (immediate, +7 s, +13 s), always with
  "Please limit requests to one every 5 seconds". Its `artlist` field names could **not** be
  observed, so it is deliberately absent rather than inferred.

**Guardian is the only one of the six that returns real article text** on a free tier (3–4k chars).
This matters directly to the "enough context for the AI" goal — the others yield a snippet only.

**NewsData.io free tier does not deliver article text:** its `content` field is the literal 28-char
string `ONLY AVAILABLE IN PAID PLANS`. It is excluded from the body candidate list so that string can
never be stored as an article body; `description` is used instead.

## ✅ Code written (uncommitted, `feat/market-admin-console`)

| File | Change |
|---|---|
| `NetJournal.Collector/Infrastructure/Sources/NewsReader.cs` | **new** — one parse for all providers; differences live in `NewsShape` (dotted paths + key env var + key query param) |
| `NetJournal.Collector/Infrastructure/Sources/NewsReaderBuilder.cs` | **new** — `SourceType = "news"`, the four-provider shape table, credential handling |
| `NetJournal.Collector/Domain/ValueObjects/SourceConfig.cs` | added `string? Provider` — read only when `Type = "news"` |
| `NetJournal.Collector/Infrastructure/Sources/ConditionalFetcher.cs` | added optional trailing `requestUrl` param; request line now `requestUrl ?? config.Url` |
| `NetJournal.Collector/Program.cs` | registered `NewsReaderBuilder` (1 line) |
| `NetJournal.Collector.Unit.Tests/Sources/NewsReaderTests.cs` | **new** — 8 tests, fixtures copied from the live responses |
| `.env` | appended `MARKETAUX_API_KEY`, `GUARDIAN_API_KEY`, `NEWDATA_API_KEY` (gitignored, `.gitignore:9`, confirmed untracked) |

**Design note — why one reader and a shape table instead of four classes:** the four providers differ
in nothing but where the fields sit, so one `JsonDocument` walk with a dotted path beats four
near-identical parsers. An unlisted provider name **throws** rather than silently returning nothing.

**Secret-leak path found and closed before shipping.** Reading `ConditionalFetcher` showed `config.Url`
is used as *both* the request URL **and** the `source_cache` Postgres key (lines 71, 136–142), and every
log/exception message prints `config.Url`. Putting an API key in the URL would have persisted the secret
to Postgres and printed it in every log line. The optional `requestUrl` splits them: the request goes to
`requestUrl`, the cache key stays `config.Url`. All three existing readers are untouched (the param
defaults to the old behavior). A test asserts exactly this.

**One tolerant date parse** covers all three live formats (ISO-8601 with zone, unix seconds, and a bare
`YYYY-MM-DD HH:MM:SS` whose zone a sibling field names) instead of a per-shape format string.

## ✅ Test status — green, and the "hang" was a real bug

**Root cause of the 62-second "infinite loop" — found and fixed 2026-12-20.**
`NewsReaderTests.Key_ShouldReachTheRequest_ButNeverTheCacheKey` built its reader with
`new NewsReaderBuilder(config, cache, NullLoggerFactory.Instance)` and **never passed the
`httpClientFactory`**. With no factory the builder calls `SourceHttp.Create(...)`, which returns a
**real** `HttpClient` (`SourceHttp.cs:19`, 30 s timeout). The test therefore left the machine and
made a live request to the nonexistent host `http://x/api`; the default pipeline
(`RateLimiterFactory.Create(config)`, exponential backoff) retried it, so ~2 × 30 s ≈ the 62 s
xUnit reported — and `handler.Requests` was empty, so `.Single()` failed.

Fix (one line): pass the factory so the fake handler is actually wired in.
`NewsReaderTests.cs` — `new NewsReaderBuilder(config, cache, NullLoggerFactory.Instance,
_ => new HttpClient(handler))`.

**Before → after, measured:** 8 tests in **62 s with 1 failure** → 8 tests in **79 ms, 0 failures**.

**This was also a rule violation, not just a slow test:** a unit test made an outbound network call.
It is the only place in the new code that did. Worth remembering when a builder has an optional
`httpClientFactory` — forgetting it fails *silently into the network*, which is both slow and a
quota burn against a real provider.

### Full backend suite — every project run individually, 2026-12-20

| Project | Tests | Duration | Status |
|---|---|---|---|
| NetJournal.Collector.Unit.Tests | 58 | 12 s | ✅ 0 failures |
| NetJournal.Market.Unit.Tests | 112 | 6 s | ✅ 0 failures |
| NetJournal.Search.Unit.Tests | 53 | 60 ms | ✅ 0 failures |
| NetJournal.Annotator.Unit.Tests | 19 | 56 ms | ✅ 0 failures |
| NetJournal.Shared.Unit.Tests | 4 | 19 ms | ✅ 0 failures |
| NetJournal.Market.Integration.Tests | 38 | 1 m 17 s | ✅ 0 failures |
| NetJournal.Shared.Integration.Tests | 11 | 16 s | ✅ 0 failures |
| NetJournal.Search.Integration.Tests | 9 | 49 s | ✅ 0 failures |
| NetJournal.Annotator.Integration.Tests | 6 | 9 s | ✅ 0 failures |
| **Total** | **310** | — | **✅ 0 failures** |

⚠️ **A full-suite run legitimately takes ~5 minutes** and `-v q` prints nothing until the end, so it
looks hung when it is not. That is the second, non-bug half of the "infinite loop" report. Run a
single project, or drop `-v q`, when you want to see it move.

Build is green: 0 errors; the 12 warnings are all pre-existing (`ApiReader.cs` CS8604/CS9113,
`RssReader.cs` CS9113, NuGet NU1902/NU1903 on `Microsoft.AspNetCore.Mvc.Core`/`WebUtilities` 2.3.0).
None originate in the new code.

**Not verified:** no end-to-end collection run has been executed against the four providers, and the
counts above are from nine separate per-project runs, not one `dotnet test src/backend/`.

## ✅ Compose fusion — market is part of NetJournal (2026-12-20)

User directive: *"market is not independent from net journal it is a part of it."*

| File | Change |
|---|---|
| `docker-compose.market.dev.yml` | **DELETED** |
| `docker-compose.dev.yml` | + `market-api`, `market-collect`, `market-articles`; postgres mounts `seed-market.sql`. 11 services, `config` VALID |
| `docker-compose.e2e.full.yml` | same three services; postgres mounts `seed-market.sql` + named volume `e2e_pgdata`. 11 services, `config` VALID |
| `docker-compose.market.e2e.yml` | **kept** — see below *(reversed 2026-12-23, see "One e2e file")* |

**Nothing was lost, verified not eyeballed:** every env entry per service was extracted from both
files and diffed — **31 entries each side**, identical except two intentional changes
(`Market__Articles__PollingIntervalMinutes` default `0`→`20`, and one comment fragment dropped).

**Two traps found while writing it:**

1. **Volume-name collision.** First named `market_pgdata`, which resolves to
   `netjournal_market_pgdata` — a volume that *already exists* (2026-12-16) holding an
   initialised Postgres. Postgres runs `/docker-entrypoint-initdb.d` **only on an empty data
   dir**, so mounting it would have silently skipped `init-db.sql` *and* `seed-market.sql`.
   Renamed `e2e_pgdata` (verified free).
2. **`--abort-on-container-exit`.** Both stacks run with it; a one-pass worker exits 0 and
   **abandons the whole stack**. Both intervals therefore default to `20`, not `0`.

The inherited host-port mappings (5433 / 5673 / 15673) are **dropped on purpose** — they existed
only to avoid colliding with the main stack; market services now reach `postgres` and `rabbitmq`
by internal hostname. **Anything pointing at 5433 now breaks**; there is one Postgres on 5432.

**`docker-compose.market.e2e.yml` kept deliberately.** It is not a runtime stack but the
deterministic gate (service `verify`, 12 curl assertions) driven by `scripts/run-e2e-market.sh`.
Folding it into `e2e.full` would bring up collector, annotator, OpenSearch and frontend to run
twelve assertions, and would put live provider calls plus an LLM dependency into a gate that must
pass on every run.

⚠️ **A dev `up` now spends provider quota** — both workers default to a 20-minute interval.

## One e2e file (2026-12-23)

The "kept deliberately" decision above was **reversed**: `docker-compose.market.e2e.yml` and
`scripts/run-e2e-market.sh` are **DELETED**. Their `verify` service moved into
`docker-compose.e2e.full.yml` so the repo has a single e2e file.

What made the earlier objection answerable rather than fatal:

- The objection was that folding it in drags live provider calls and an LLM into a gate that must
  pass every run. That does not happen — the moved `verify` service is unchanged in substance and
  still calls no provider and no model. What changed is only *which file* declares it.
- The real hazard is `--abort-on-container-exit`: `verify` exits as soon as its assertions finish,
  and an exiting container aborts **every** container — which would kill the Playwright run
  mid-flight. So it sits behind `profiles: ["market"]` and is not started by a plain `up`.

    docker compose -f docker-compose.e2e.full.yml --profile market run --rm verify

  `run --rm` also starts only `verify` + its dependency chain (`market-api` → `postgres`,
  `rabbitmq`) — not collector, annotator, OpenSearch or frontend — so the gate stays as light as
  the standalone file was.

`scripts/verify-market-e2e.sh` (the assertions) is kept; the market service it points at is now
`market-api`, so `MARKET_URL` is `http://market-api:8080`.

## ✅ Fused stack started + market pipeline run (2026-12-20)

The fused `docker-compose.dev.yml` was started for real (postgres + rabbitmq healthy), then one
collection pass and one articles pass were run. LM Studio was up (`gpt-oss-20b` loaded).

**Collection — worked.** `6 instruments, 6 quotes, 21 skipped (session not final), status
succeeded`. The 21 skips are the 2026-12-18 market-hours gate doing its job: at 08:00 UTC the Asia
sessions are final, Europe/US are not. Seed landed clean (11 providers, 27 instruments).

**Articles — ran, produced nothing, and the reason is data, not code:**
```
Market articles: no instrument moved >= 2% on 12/20/2026
Market articles complete: 0 candidates, 0 drafted, 0 unverified
```
Every instrument in the fresh volume has exactly **one** quote date, so no % move is computable.
Today is Saturday 12-20 and Europe/US were skipped, so collecting more today will not fill the gap.

**The history that would unblock it exists, in an orphaned volume.**
`netjournal-market_market_pgdata` (from the deleted stack) holds **65 quotes across 5 dates**
(12-15 → 12-18, plus 2 on 12-20), **all 27 instruments with 2+ distinct dates**, and **16
generated articles**. Copied to `nj_probe` and inspected — the original was not touched.

Verified before proposing anything:
- table sets **identical** to the live DB;
- `market_quote` columns (name/type/nullable) **identical**;
- all **6** quotes in the live volume are **present** in the old 65 — so swapping loses nothing.

**The swap was then approved and done** (user: "Restore the history"). `netjournal_pgdata` was
removed and re-populated from the untouched original; the stack restarted healthy with
**11 providers, 27 instruments, 65 quotes, 16 articles, 161 runs**. `nj_probe` is still on disk
as a backup copy and can be deleted.

### ✅ Articles actually generated — 14 new drafts

| Pass | Target | Result |
|---|---|---|
| 1 | latest (12-20) | `0 candidates` — only XAU/XAG have a 12-20 quote, nothing to compute a move from |
| 2 | 2026-12-18 | `7 candidates, 0 drafted` — **idempotency working**, all 7 already had both languages |
| 3 | 2026-12-17 | **`8 candidates, 14 drafted, 9 unverified`** in ~2 min |

Pass 2 looking like a failure is not one: `market_article` is `UNIQUE (topic_key, language)` and
the 16 articles from 2026-12-19 already covered all seven 12-18 movers in FR and EN. Pass 3 found
a date with real work left.

Drafted on 12-17: ^IXIC, ^GSPC, ^DJI, GOOGL, MSFT, META, AMZN — FR and EN each. NVDA:2026-12-17
was skipped because both of its languages already existed. **8 candidates − 1 covered = 14.**

Totals now: **30 articles, 15 topics, all `draft`** (16 rows on 12-17 across 8 instruments,
14 on 12-18 across 7). Nothing was published — every row is still a draft awaiting review.

The handler counted **9 untraceable figures** and did not silently publish them; that is the
honesty mechanism doing its job, and it is a review signal, not a defect.

### ⚠️ `news_refs` is still `[]` — and this is the open loop

Every newly drafted article has `news_refs = []`. That is the complaint raised earlier
("how come news_refs is []?"), and it is **exactly what the four news providers were built to
fix** — the market handler builds its context from NetJournal article headlines, and the corpus
has no financial/news depth for these tickers. It stays open until a `news` source is added to
`Collector:Sources` (gap T8.10) *and* the collector actually runs against it. Neither has happened.

**Two benign warnings observed, not investigated:** `libgssapi_krb5.so.2` missing (Npgsql
Kerberos probe) and a compose notice that `netjournal_pgdata` "was not created by Docker Compose".

## 📋 What is NOT done

1. ~~Fix the red test~~ — **done 2026-12-20**: the missing `httpClientFactory`; see above.
2. **`Collector:Sources` entries** for the four providers, in **both** query modes (ticker-scoped and
   any-subject). Verified absent: `appsettings.Development.json` holds **48 sources, all `rss`, zero
   `news`** — so the readers are registered in DI but nothing invokes them yet.
3. ~~Full backend suite re-run~~ — **done 2026-12-20**: 310 tests / 0 failures, per-project table above.
4. **Decide `.env`'s Alpha Vantage key.** `.env` already held a *different* `ALPHAVANTAGE_API_KEY`
   (16 chars) than the one supplied this session. It was **not** overwritten, because that one was not
   tested. `FINNHUB_API_KEY` was already present and identical — not re-written.
5. `IMarketDataProvider` still sits in `Market/Domain/Abstractions/`, contrary to CLAUDE.md's
   "interface defined in `NetJournal.Shared`". Flagged, not fixed.
6. The `NetJournal.Market.Collector` split was raised and **not decided**; recommendation was to defer.
   The 2026-12-20 compose fusion points the same way — Market is a part of the product, not a
   separate service.
7. **Neither fused compose stack has been started.** Both are config-validated
   (`docker compose config`, exit 0) only. The 2026-12-18 market quotes live in an unreferenced
   volume (`netjournal-market_market_pgdata`); a `down -v` + `up` restarts from `seed-market.sql`,
   not from that history.
8. **k8s and `azure-pipelines.yml` still do not mention Market** (SPEC gap 15, still open). The
   fusion touched compose only.

## 🔎 Open questions carried over (unchanged)

- **Corpus coverage:** the main DB has zero ASML / Brent / DAX rows — no matcher fixes that.
- **Scheduled article worker:** implemented and unit-tested, **never started**;
  `MARKET_ARTICLES_INTERVAL_MINUTES` is unset.
- **`NG0100` in market-admin `app.ts`:** `lastRunLabel` calls `Date.now()` in the template.
  Diagnosed, unfixed, not requested.
- Generated article bodies name internal tables ("The data are sourced from NetJournal market_quote…").
- Existing PascalCase `news_refs` rows have no backfill.
- Root `package.json` / `yarn.lock` are accidental-install junk, left untracked.

---

---

# 📥 First real collection run — and why it never worked before (2026-12-20, later session)

**User directive:** *"continue collection articles from api."*

## The blocker was not the news readers — it was that the dev collector collected nothing

The first run reported **`Collection complete: 0 retrieved, 0 new articles`** in the same second it
started, with **zero warnings**. Two independent causes, found by A/B not by reading:

1. **`ASPNETCORE_ENVIRONMENT` does not set the environment of a generic-host Worker.** Both compose
   files set it for `collector`; `Host.CreateApplicationBuilder` reads **`DOTNET_ENVIRONMENT`**. The
   host therefore came up in **Production**, never read `appsettings.Development.json`, and
   `Collector:Sources` — which exists *only* in that file — was **empty**. The dev collector has
   been a silent no-op loop this whole time.
   *Proof:* `ASPNETCORE_ENVIRONMENT=Development` alone → `0 retrieved, 0 new`, no warnings;
   `DOTNET_ENVIRONMENT=Development` → the 55-source list loads.
   `docker-compose.e2e.full.yml` was never affected because it injects its 9 sources as
   `Collector__Sources__*` **env vars**, which load regardless of environment.
2. **Two captive dependencies made the worker unbuildable in Development.** DI scope validation is
   ON there, so `Host.Build()` threw: first `ICommandHandler<,>` (handlers are `AddScoped` in
   `AddCQRS`), then — once that was fixed — `MassTransit.IPublishEndpoint` (MassTransit registers it
   scoped). A singleton `BackgroundService` cannot hold either.

   | File | Change |
   |---|---|
   | `Collector/Worker/CollectWorker.cs` | `ICommandHandler<,>` → **`IDispatcher`** (singleton, opens its own scope per send — the shape `MarketCollectWorker` already uses); `IPublishEndpoint` → **`IServiceScopeFactory`**, scope opened per `BusReadyProbe` tick |
   | `Collector.Unit.Tests/Worker/CollectWorkerTests.cs` | the one construction site follows; `using Microsoft.Extensions.DependencyInjection` added |

   **58 Collector unit tests, 0 failures** after the change.

## The seven `news` sources, and the run

Every URL was probed live **before** being written to config — the two facts below were not assumed:

- **Guardian `section=` takes ONE value.** `section=business,economy` answers HTTP 200 with **0
  results**; `section=business` alone returns 20. A comma list is a silent empty, not an error.
- **NewsData `category=business` without `language=en` returns non-English junk** (the first probe
  came back in Russian). `language=en` is what makes it finance news.

`Finnhub /company-news` was **not** used: it requires `from`/`to` dates and the collector has **no
date templating**, so a hardcoded window would freeze on that window forever. `/news?category=general`
is date-free and was used instead.

`docker-compose.dev.yml` also gained the four key names (`MARKETAUX/FINNHUB/GUARDIAN/NEWDATA_API_KEY`)
and `DOTNET_ENVIRONMENT=Development`.

**Result — `433 retrieved, 424 new articles`**, table went 35 → **459 articles**:

| | count |
|---|---|
| `source_type = rss` | 370 |
| `source_type = news` | **89** |
| status `pending_annotation` | 424 |

All **7** news URLs are in `source_cache`, each stored **keyless** — the credential never reached the
cache key, verified in the live database, not just in a test.

| Source | Articles | Body length |
|---|---|---|
| The Guardian — Business | 20 | avg **10 018** chars, max 53 485 |
| The Guardian — Technology | 20 | avg 7 166 chars |
| marketaux / finnhub / newsdata | 49 | publisher-named rows (their `source` field wins over the configured `Name`) |

`content like '%ONLY AVAILABLE IN PAID PLANS%'` → **0 rows**. The NewsData exclusion held in production
data, not only in the fixture.

**32 sources failed and were isolated** — all 32 are `economic-research.bnpparibas.com` returning
**404**. Pre-existing dead feeds in the dev list, correctly quarantined by the per-source try/catch.
Not caused by this change. **Resolved below — the 32 entries were removed.**

## 🔄 The 32 BNP Paribas feeds re-pointed to the new pattern (2026-12-20)

User supplied a replacement pattern — `https://economic-research.bnpparibas.com/en/Rss/Eco-Flash` —
and asked for the dead URLs to be changed to it. **Probed first**, and the probe found something
worth recording because it nearly produced the wrong conclusion.

That URL answers **HTTP 200** with a **109-byte empty shell** and **zero `<item>` elements**:

```
<rss xmlns:a10="…" version="2.0"><channel><title /><description /></channel></rss>
```

Facts established by probe, not assumed:

- All **27** URLs that transform cleanly (`/RSS/fr-FR/` → `/fr/Rss/`, `/RSS/en-US/` → `/en/Rss/`)
  return 200 with that same empty body.
- A browser `User-Agent` changes nothing; the locale-less `/Rss/Eco-Flash` **301-redirects to the
  same empty shell**; `/en/research` is a 404.
**I read those empty shells as dead feeds and removed all 32. That was wrong.** The user corrected
it: the emptiness is **a bug on BNP's production side right now**, and the URLs *are* the new
pattern — they will resolve once BNP fixes it. Removing them would have thrown away the correct
configuration over a temporary upstream fault.

**All 32 restored with the new pattern** (`/fr/Rss/`, `/en/Rss/`), `appsettings.Development.json`
back at **55 sources** (48 `rss` + 7 `news`), JSON re-validated, both compose files `config` VALID,
zero `/RSS/` occurrences left.

### Confirmed correct against the publisher's own listing (2026-12-20)

`/fr/Rss` and `/en/Rss` are both live pages listing **16 feeds each**. Their slugs were scraped and
diffed against the config:

```
config BNP urls    : 32
/fr/Rss page slugs : 16
/en/Rss page slugs : 16
config == fr ∪ en  : True
not on any page    : []      missing from config: []
```

**The mechanical transformation produced exactly the right 32 URLs — zero invented, zero missing.**
The five slugs that 404'd on direct fetch (`Le-Petit-Atlas-de-l-economie-francaise`,
`Podcast---En-ECO-dans-le-texte`, `Hors-Serie`, `Scenario-et-previsions`, `Podcast---Macro-Waves`)
**are listed on those pages**, so the 404 is part of the same upstream fault, not a wrong URL.
Nothing was guessed and nothing needed correcting.

⚠️ **Consequence to expect until BNP fixes it:** the 27 that answer return 200-with-**zero items**,
so the collector fetches them **silently** — no warning, no articles. The 5 listed-but-404 ones will
keep logging an isolated-source warning each cycle. Both behaviours are upstream, not ours.

## Still open

- ~~**`docker-compose.e2e.full.yml` still sets only `ASPNETCORE_ENVIRONMENT`.**~~ — **moot as of
  2026-12-22.** The env-var injection this note was guarding has been removed (the list moved into
  the database) and replaced by a seed mount, in that stack and in
  `docker-compose.collector.real.yml`. The risk it described — silently collecting nothing — came
  true for three stacks and is fixed; see the 2026-12-22 section at the top.
- **The collector Docker image is 3 days old** (`ghcr.io/bbedis/netjournal-collector:latest`,
  `pull_policy: if_not_present`) and predates `NewsReader`. A compose `up` will reuse the stale image
  and collect **zero** news articles. `docker compose build collector` is required first.
- The run above was from **source** (`dotnet run`), not from the image.

---

**Session completed:** 2026-12-20  
**Focus:** news/article providers wired into `Collector:Sources`; first real collection run  
**Blockers:** none red.  
**Honesty note:** the 433/424 figures and the 7 cache rows are read from the live database. The
environment-variable and captive-dependency causes are verified by A/B run and by the DI exception
text, not inferred.

**Full suite re-run after the `CollectWorker` change: 310 tests, 0 failures** — but note that
`dotnet test src/backend/` ran only **8** of the 9 test projects; `NetJournal.Shared.Unit.Tests`
(4) was silently skipped and had to be run explicitly. 306 + 4 = 310.

Not verified: the collection has **not** run inside the Docker image.
