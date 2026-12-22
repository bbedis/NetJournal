# Collector registry in the database — providers, sources, scheduling & quota

Date: 2026-12-22 · Amends [`SPEC.md`](../../../SPEC.md) §3.4 / §4.1 / §5
· Status: **APPROVED design, NOT implemented** (except the anchor mechanism — see §What is already built)
· **Amended 2026-12-22 (2nd):** the requester redirected the scope mid-implementation, from
  *"cadence in config"* to *"providers & sources & scheduling in the database, with quota
  accounting"*. The first version of this document designed a ~15-line change that added no table.
  That version is **superseded**; what survives of it is recorded in §What is already built.
· Provenance: every claim below was **read from source, from the DDL, or from a published pricing
  page**. Nothing here was run. Quota figures are third-party readings — see §Facts.

---

## What is already built (and what it means here)

Written and green before the redirect. It is the **mechanism**, and the mechanism is orthogonal to
where the configuration lives, so it survives:

| Change | File | Survives? |
|---|---|---|
| `int? CadenceMinutes = null` on `SourceConfig` | `Domain/ValueObjects/SourceConfig.cs` | **Yes** — the value object a reader is handed; its *source* changes, not its shape |
| Anchor `next_attempt_at` on 2xx / 304 instead of clearing it | `Infrastructure/Sources/ConditionalFetcher.cs` | **Yes** — this is the gate the whole design reuses |
| 429 persists the later of `Retry-After` and the cadence | same | **Yes** |
| Scheduled skip no longer logs "cooldown" | same | **Yes** |
| 4 new tests (360 → per-provider numbers were never written) | `ConditionalFetcher.Unit.Tests/Sources/` | **Yes** — 62/62 green at the time of the redirect |

What does **not** survive: the plan's estimate of *"~15 lines across 3 files + 9 tests"* and the
decision *"no new table, no schema change"*. Both are dead. The new scope is a sprint, not a patch.

One correction to the earlier plan, recorded here because it was my error: the plan said the 429
branch would take the later of the two values with *"one `Math.Max`"*. `System.Math` has **no
`DateTime` overload** — the code would not compile. It is a comparison now. Do not repeat that in
the next plan.

---

## Intent / why

Two things are true at once and neither is sufficient alone.

**Today every source shares one global interval** (`Collector:PollingIntervalMinutes`, else
`Collector:PollingIntervalHours`, default 6 h — `CollectWorker.cs:28-33`). An RSS feed can be polled
every cycle without harm; a free-tier news API has a daily quota and must not be. So a *cadence* is
needed, and it is needed per provider, because the API key is the quota unit.

**But a cadence is not a quota.** A cadence is a freshness knob: it says "this source is worth
checking this often". A quota is an allowance: it says "this key may spend this much per day". Sizing
a cadence by hand against a third-party reading of a pricing page (see §Facts, and guardian's
contradictory figures) is a guess dressed as arithmetic. The codebase already solved this properly
for Market: store the provider's own limits, **count the attempts**, and close the gate when the
allowance is spent (`market_provider.rate_per_day`, `market_provider_usage`, and the comment on
`IMarketProviderUsageRepository`: *"Callers must call this BEFORE issuing the request, so a call that
later fails is still counted against the provider's allowance"*).

So the requester's redirect is not a preference — it is the shape the codebase already uses for the
same problem. The three things separate cleanly:

- **cadence** → how often a source is worth fetching (freshness)
- **rate_per_day** → what the key allows (allowance)
- **usage count** → what we have actually spent (enforcement)

---

## Goals

1. **Providers and sources live in the database**, editable as data, mirroring `market_provider`.
2. A source with a cadence is fetched at most once per that cadence, **independent of the global
   polling interval**.
3. **Attempts are counted per provider per day** and the gate closes when the allowance is spent —
   so a lowered limit takes effect without a deploy, and a 404 that still costs its allowance is
   visible.
4. **Last-collection state is readable**, so an operator (and later an admin console) can see when a
   source was last touched and why it is being skipped.
5. RSS keeps its current behavior by default: polled every cycle, unscheduled.
6. **News credentials never reach the database** — the provider row stores the env var *name*.

## Non-goals

- An **admin console** for the collector registry. Market has one (this branch,
  `feat/market-admin-console`); building a second is a separate piece of work. This change makes the
  data editable *by SQL* and leaves the UI out of scope. See §Open decisions.
- Migrating `source_cache` to key on a source id. `source_url` stays the primary key and the cache
  key; no existing row moves.
- Changing the global polling interval, the 429 backoff, or the per-source concurrency cap.
- Scheduling the Market collectors — they already anchor `NextAttemptAt` and are not touched.
- Syncing `k8s/01-configmap.yaml` with the running source list (`SPEC.md` gap 1). It is behind by the
  7 news sources and the BNP spelling — a stale mirror of dev, not a second environment. Note this
  design *ends* that class of drift rather than fixing this instance: there is one list, in the
  database.

## Constraints (project rules)

- **I1** — no third-party library beyond the existing wrappers. Npgsql stays confined to
  `SourceCacheRepository` and the new repositories; `Dapper` likewise. No new dependency.
- **I2** — house `IDispatcher`, no MediatR.
- **I5** — behavior ships with its tests, same change. xUnit + NSubstitute + FluentAssertions;
  fakes / In-Memory only in tests.
- **Keys are never in config, appsettings or the database.** `market_provider.auth_header` stores the
  env var NAME; the factory resolves the value from the host environment. The collector's news
  provider row must follow the identical rule — this is the rule that the existing
  `NewsReaderBuilder` already obeys by appending the key to the *request* URL only.
- **I3** — the DDL is maintained in **two mirrored places**: `docker/init-db.sql` and
  `k8s/10-postgres.yaml`. Keep them in step, because commit `254c83d` exists to fix exactly this
  omission for the market tables. Note the weight: only `docker/init-db.sql` is *exercised* — the
  manifest has never been applied — so a divergence there is latent, not a live outage.

---

## Facts (read 2026-12-22)

### The precedent already exists

1. **`market_provider`** (`docker/init-db.sql:42-53`) stores `name UNIQUE`, `base_url`, `auth_header`
   (the env var NAME), **`rate_per_min` / `rate_per_day` / `rate_per_month`**, `enabled`, and
   timestamps. Its entity doc-comment says: *"what we may call, how often, and the provider's verified
   quota windows … Admin-editable, data not code."* That is the exact shape this design needs.
2. **`market_provider_usage`** (`:57-62`) is `(provider_id, usage_date) → calls`, with the comment:
   *"Incremented before every request, so a 404/429/quota-rejected call is never invisible."* The
   repository interface states the reason it replaced deriving usage from `market_quote.collected_at`:
   a run whose calls all 404'd looked like a free day and the quota gate never closed.
3. **`market_instrument`** (`:64-75`) already carries `provider_id` FK, **`fetch_frequency`** and
   **`last_fetched_at`** — so per-item scheduling and last-collection state are already house pattern.
4. **`market_instrument_source`** (`:93-101`) is the join table between instruments and providers —
   the precedent for a source row pointing at a provider row.

### The collector today

5. **The source list is bound from configuration at startup** and frozen:
   `Program.cs:60` does `Configuration.GetSection("Collector:Sources").Get<List<SourceConfig>>()`,
   then registers **one `AddSingleton<ISourceReader>` per source** (`:61-65`).
   `CollectArticlesHandler:14` injects `IEnumerable<ISourceReader>` and materialises it to an array at
   `:28`. A DB-driven list therefore changes the *lifecycle*, not just the storage.
6. **The provider table is a static dictionary** — `NewsReaderBuilder.Providers`, four entries
   (marketaux, finnhub, guardian, newsdata), each a `ProviderSpec(NewsShape Shape, string KeyEnv,
   string KeyParam)`. `alphavantage` and `gdelt` are deliberately absent (documented in the class
   doc-comment: a premium endpoint, and an endpoint that rate-limits this network before returning an
   article).
7. **A missing provider key takes the collector down at startup**, not a skipped source:
   `NewsReaderBuilder.Build` throws `InvalidOperationException` while DI resolves the reader
   (`:70-73`). Moving providers to the DB moves that failure from *startup* to *per cycle* — see
   §Risks.
8. **`source_cache` has four columns** (`docker/init-db.sql:26-32`): `source_url` PK, `etag`,
   `last_modified`, `next_attempt_at`, `updated_at`. **`updated_at` is maintained by the upsert**
   (`SourceCacheRepository.cs:64`, `updated_at = now()` on conflict) **but is never read back** —
   `CacheRow` selects only `etag, last_modified, next_attempt_at` (`:42`), and `SourceCacheEntry`
   does not carry it. So "last collection" is **half-present**: the column exists, nothing sees it.
   Note it is *last write*, not *last success* — a 304 and a 429 both bump it.
9. **There is one environment, not two.** Per the requester (2026-12-22): *"k8s is not yet configured
   with real prod, it is set like dev for now, and dev = prod for now."* So `k8s/01-configmap.yaml` is
   a **mirror of dev**, not a separate production — and it has never been applied to any cluster.
   The list that runs is **55 sources** (48 rss + 7 news) in
   `NetJournal.Collector/appsettings.Development.json`; `docker-compose.dev.yml` injects no
   `Collector__Sources__*` of its own (its comment at line 7 says so). News: marketaux ×2, finnhub ×1,
   guardian ×2, newsdata ×2, all `RateLimit: 2`. The configmap separately carries 48 sources, all rss,
   in 184 `COLLECTOR__SOURCES__*` lines — it is simply **behind** the running config, and the two were
   never meant to be different environments.
10. **There is no provider divergence to reconcile.** The configmap configures zero news sources, so
    it configures zero providers. Measured 2026-12-22, the two lists differ by 39 URLs (39 in the
    running config only, 32 in the configmap only, 16 shared) — and that is **not** a provider
    problem. It decomposes as: **7** = the news sources the configmap has not caught up with;
    **32 + 32** = the *same* 32 BNP topics, the configmap still carrying the older `/RSS/fr-FR/`
    spelling. Seeding the provider table is therefore trivial: four rows, seeded once, wherever a
    source names one. Bringing the configmap in line with the running list is a **sync**, not a
    reconciliation of two environments.
11. **The 32 BNP feeds are empty because BNP moved their RSS links — a known transient, not a defect
    in our config.** Per the requester (2026-12-22): *"bnp website was updated and rss link was moved.
    it is empty for now waiting fix."* Verified by probe the same day: the path BNP's own site
    publishes (`/fr/Rss/Eco-Brief`, linked from their `/fr/rss` landing page) returns HTTP 200 with an
    empty shell — `<channel><title /><description /></channel>`, no items — in **both** the `fr` and
    `en` trees. Older spellings fare no better: `/RSS/fr-FR/<Topic>` 301-redirects to
    `/fr/rss/<topic>`, which is equally empty, and `/en/rss/eco-brief` answers a plain-text
    `Publication type 'eco-brief' not found.` **Limit of the probe: 7 slugs of 32, mostly the `fr`
    tree.** The consequence for this design is narrow but real: an empty feed is HTTP 200, so it
    looks like success, trips no 4xx, and stores nothing — the source contributes nothing until BNP's
    links are fixed, and **the sources stay in the registry**. Nothing here should be "fixed" by
    deleting them.
12. **`docker-compose.dev.yml` deliberately injects no `Collector__Sources__*`** (its own comment at
    line 7 says so), so appsettings is the single source of truth in dev.

### The consequence that can break the harness

13. **`docker-compose.e2e.full.yml:113-148` injects its 9 sources by environment variable** —
    `Collector__Sources__Count=9` plus 36 `Collector__Sources__N__{Type,Url,RateLimit,Name}` lines,
    all `Type=rss`. **This stops working when the list moves to the database.**
    `tests/e2e/collector-real-feeds.spec.ts:19` states the dependency outright: *"source_name is
    SourceConfig.Name (see RssReaderBuilder.Build), so the asserted names MUST"* match — and it
    asserts `SELECT DISTINCT source_name FROM articles` (`:66-69`). The e2e gate must be **seeded**,
    not configured. This is the largest hidden cost of the redirect.

### Published free-tier limits (read off each provider's own docs, 2026-12-22)

**Corrected in place.** The first version of this section quoted aggregator readings of pricing pages
and two of those figures were **wrong**: marketaux is 25 requests/day, not 100 — four times tighter —
and guardian is 500/day, which settles a 100-vs-500 dispute the draft left open. The table below is
read from each provider's own documentation instead.

| provider | per min | per day | per month | articles/req | source |
|---|---|---|---|---|---|
| marketaux | — | **25** | — | **3** | marketaux.com/pricing |
| finnhub | **60** | — | — | — | finnhub.io/pricing (+30 calls/sec, all plans) |
| guardian | **1 call/sec** | **500** | — | — | open-platform.theguardian.com/access/ |
| newsdata | 30 credits / 15 min | **200 credits** | — | 10 max | newsdata.io/documentation/api-rate-limit |

Neither marketaux nor guardian publishes a monthly figure.

Cadence rule: **≤ 25% of the real published daily cap, rounded up** (longer = safer).

| provider | real cap | sources | cadence | calls/day | share |
|---|---|---|---|---|---|
| marketaux | 25/day | 2 | **480 min** | 6 | 24% |
| guardian | 500/day | 2 | **30 min** | 96 | 19% |
| newsdata | 200 credits/day | 2 | **60 min** | 48 | 24% |
| finnhub | no daily cap (60/min) | 1 | **60 min** | 24 | n/a |

The anchor is a **floor, not a ceiling**: a cadence longer than the global poll still throttles, so
marketaux at 480 min is fetched every 8 h even though the global poll is 6 h.

**Honesty note — what is still not verified.** These are documentation figures, not measurements.
Newsdata's unit is *credits*, not requests, and **it is not verified that one request costs one
credit** — which is why `docker/seed-collector.sql` seeds newsdata with `rate_per_day = NULL` rather
than 200: a wrong allowance is worse than none, because the counter would close the gate early and
look like a dead collector. Marketaux's "3 articles per request" also contradicted the previously
configured `limit=50`; both source URLs are now `limit=3`. **This table is precisely why the quota
now lives in the database and is counted**: a hand-picked cadence sized against these numbers is a
guess, whereas a counted allowance is a fact about our own traffic.

---

## Approaches

### (a) Anchor `next_attempt_at` on success — **built, kept**

`ConditionalFetcher` already reads and honours the column. Writing `now + cadence` instead of `null`
makes the existing gate do the scheduling. Roughly fifteen lines, no new type. **Done and green.**

### (b) A key-level anchor row — **rejected**

A purist reading of "per-provider" would gate a synthetic `source_cache` row keyed by provider.
Rejected: a new key namespace in a table keyed by source URL, and it decides *which* of the provider's
sources fetches (the other goes stale for two windows). Superseded by something better: the quota is
now **counted**, so the allowance is enforced per provider regardless of how many sources share the
key — which was the entire reason to want a key-level anchor.

### (c) A `Collector:NewsPollingIntervalMinutes` global — **rejected**

One number for four providers whose limits are not one number.

### (d) Registry in the database — **decided by the requester, 2026-12-22**

Providers and sources become rows, mirroring `market_provider`. This is the house pattern for the same
problem, it ends the config/manifest drift by having one list, and it makes the cadence and the limits
editable without a deploy.

### (e) Re-read the registry each cycle — **decided by the requester, 2026-12-22**

`Program.cs` stops binding sources into DI. The handler reads the enabled rows per cycle. A cadence or
limit edit takes effect on the next cycle. Cost: one query per cycle, against 55 HTTP fetches.

### (f) Count attempts like Market — **decided by the requester, 2026-12-22**

A usage counter, incremented **before** the request. The earlier version of this document listed quota
accounting as a non-goal; that is reversed, and the reason is the Market comment at fact 2 — deriving
usage from successes silently under-counts every failed call.

### (g) ONE shared registry for both services — **decided by the requester, 2026-12-22**

The earlier draft proposed a separate `collector_provider` + `collector_provider_usage`. **Reversed.**
The quota is a property of the *API key*, and one key can serve both Market and the Collector — so two
registries would each hold half the truth and neither could close a gate that the other had already
spent. The registry and the counter are shared; Market's admin console is the NetJournal admin
console, because Market is part of NetJournal.

**The overlap is real but small, and today it is dormant.** `FINNHUB_API_KEY` is the only key named by
both sides (measured 2026-12-22: Market seeds `EODHD, TWELVEDATA, ALPHAVANTAGE, TIINGO, MARKETSTACK,
FMP, FINNHUB, POLYGON`; the Collector uses `FINNHUB, GUARDIAN, MARKETAUX, NEWDATA`). But Market has
**no finnhub implementation** — `MarketDataProviderFactory` knows eight providers and finnhub is a
seeded placeholder with `enabled = FALSE` and `NULL` limits. So the Collector's finnhub spend is
currently the whole spend, and this design is about what must be true *when someone adds one*.

**The split is derived, not a column.** A provider row cannot carry a `kind` of `market` or `news`,
because finnhub would need to be both. Which providers serve which purpose falls out of who references
them: `market_instrument.provider_id` for market data, `collector_source.provider_id` for articles.
finnhub appears in both lists. That is the correct model and it costs no discriminator.

---

## Design (what changes)

### Schema — ONE new table, plus two columns on the existing registry

The registry and the counter are **not** duplicated (approach g). `market_provider` and
`market_provider_usage` already exist and already hold the right shape, so the news providers are
*added to them* rather than given a parallel pair of tables.

**New table — the collector's source list only:**

```sql
-- The collector's source list, moving out of Collector:Sources config. Url stays the cache key, so
-- it stays unique and keyless. provider_id points at the SHARED market_provider registry.
CREATE TABLE IF NOT EXISTS collector_source (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    type            TEXT NOT NULL,        -- rss | api | scraper | news
    url             TEXT NOT NULL UNIQUE,
    name            TEXT,
    rate_limit      INT  NOT NULL DEFAULT 5,
    provider_id     UUID REFERENCES market_provider(id),
    cadence_minutes INT,                  -- NULL = fall back to the provider's; else unscheduled
    css_selector    TEXT,                 -- scraper only
    article_xpath   TEXT,                 -- scraper only
    enabled         BOOLEAN NOT NULL DEFAULT TRUE,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);
```

**Two columns added to `market_provider`** — both nullable, so no existing row changes meaning:

```sql
ALTER TABLE market_provider ADD COLUMN IF NOT EXISTS key_env         TEXT;
ALTER TABLE market_provider ADD COLUMN IF NOT EXISTS cadence_minutes INT;
```

`key_env` duplicates what `auth_header` already does — **`auth_header` is the column to use**, and
`key_env` is *not* added. It is recorded here only because the first draft of this document invented
it; `auth_header` already stores the env var NAME and that rule is not to be forked.

So the only DDL that is genuinely new is `collector_source`, plus `cadence_minutes` on
`market_provider`. Everything else already exists.

**`source_cache` gains nothing.** `next_attempt_at` is already the gate; `updated_at` is already
maintained and simply needs to be *read* (see below).

### What the shared registry means in practice

- **`market_provider` gains three rows** — marketaux, guardian, newsdata. finnhub is already there
  (`docker/seed-market.sql:56`) as `enabled = FALSE` with `NULL` limits; it needs its limits filled in
  and, if the Collector is to use it, `enabled = TRUE`.
- **One counter, one cap.** Both services increment `market_provider_usage` before the request, so a
  provider used by both is spent from a single daily allowance. That is the guarantee the requester
  asked for, and it falls out of sharing the table rather than from any new code.
- **`bnp-rss` is a provider row** with `auth_header = NULL` and no quotas, referenced by the 32 BNP
  feeds — the same shape `market_provider` already gives `frankfurter` and `yahoo`. It groups them in
  the admin instead of leaving 32 anonymous rows.
- **The admin console is Market's.** It already has `features/providers`; it gains a view of which
  collector sources use each provider. Whether that is a second section or a column on the existing
  one is a UI decision, not a schema one.

### What stays in code, and why

**`NewsShape` stays in `NewsReaderBuilder`.** It is a nested structure of field names read off *live*
API responses on 2026-12-20 (`NewsShape(["response","results"], "webTitle", "webUrl",
["fields.body","fields.trailText"])`). That is engineering knowledge, not operator configuration:
a wrong value in a console would not fail loudly, it would **silently empty the corpus** — the exact
failure the existing `UnexpectedShape_ShouldThrow_NotReturnEmpty` test exists to prevent. The DB row
names the provider; the code knows its shape. An unlisted provider still throws.

This is the one place the redirect does **not** mean "data replaces code", and it is deliberate.

### Loading — `Program.cs` and the handler

- `Program.cs:60-65` loses the `Collector:Sources` binding and the per-source `ISourceReader`
  singletons. It registers the builders, the factory, and the registry repositories.
- `CollectArticlesHandler` takes `IEnumerable<ISourceReader>` → the registry repository, reads the
  enabled sources per cycle, and builds a reader per source through the existing
  `ISourceReaderFactory` (unchanged).
- `SourceConfig` is constructed from the row. Its shape does not change, so every reader and every
  existing test that builds one keeps working.

### Quota gate — `ConditionalFetcher`

Two additions beside the cadence anchor that is already built:

1. **Count the attempt before the request** — `RecordCallAsync(providerId, today)`. Before, not after,
   for the reason at fact 2.
2. **Close the gate when the day's allowance is spent** — if `rate_per_day` is set and
   `CountCallsAsync(providerId, today, today) >= rate_per_day`, skip the source with the same
   `CooldownActive` outcome and anchor `next_attempt_at` to the next GMT midnight.

So a provider row can stop collection without any cadence arithmetic, and the cadence remains a
freshness knob rather than the only thing standing between us and a banned key.

### Last-collection state

`SourceCacheEntry` and `CacheRow` gain the existing `updated_at` column (fact 8). It is already
written; reading it costs one field and one column in the SELECT. It is *last write*, not *last
success* — the doc-comment must say so, because an operator will otherwise read a 304 as a success.

---

## Tests

| Test | Asserts |
|---|---|
| `FetchAsync_WithCadence_ShouldAnchorNextAttempt_InsteadOfClearingIt` | **built, green** — 2xx anchors, validators refreshed |
| `FetchAsync_304_WithCadence_ShouldReAnchor_PreservingValidators` | **built, green** — the trap: an unscheduled 304 must not upsert |
| `FetchAsync_429_WithCadence_ShouldPersistTheLaterOfTheTwo` | **built, green** — neither value shortens the other |
| `RecordCall_ShouldHappenBeforeTheRequest` | a 404/429 still costs its allowance |
| `DailyAllowanceSpent_ShouldSkipSource_WithNoHttp` | the counter closes the gate; anchored to next midnight |
| `DisabledSource_ShouldNotBeFetched` | the registry's `enabled` flag is honoured per cycle |
| `ProviderWithoutKey_ShouldSkipTheSource_WithALoudLog` | the startup throw becomes a per-cycle skip (see §Risks) |
| `UnknownProvider_ShouldThrow` / `MissingKey_...` | existing tests, restated against the DB-backed table |
| `SourceFromDatabase_ShouldReachTheReader_WithItsCadence` | the row → `SourceConfig` mapping carries the cadence |

No e2e assertion on the cadence itself: the e2e stack configures no news sources. But the e2e stack
**must be re-seeded** (fact 13) or it breaks — that is a harness change, not a test.

---

## Open decisions (not made here — do not assume)

1. **An admin console for the collector registry.** Market has one on this branch. Building a second
   UI is out of scope for this design; the data is SQL-editable meanwhile. *Confirm before building
   one.*
2. ~~**Where the repository interfaces live.**~~ **Resolved by building it.** `MarketProvider`, its
   two repository interfaces and their Postgres implementations now live in `NetJournal.Shared`,
   beside `PostgresArticleRepository` and `SourceCacheRepository`, and Market references them from
   there. The registry is shared, so a collector-local copy would have been a second truth.
3. ~~**The cadence values.**~~ **Resolved by the plan, and seeded.** The rule is ≤ 25% of the real
   published daily cap, rounded up: marketaux 480 min, guardian 30, newsdata 60, finnhub 60. Cadence
   lives on the provider row and a source inherits it unless it sets its own; it is a freshness knob,
   not the quota — `rate_per_day` is that, and `market_provider_usage` enforces it.
4. ~~Whether to seed the 32 BNP feeds.~~ **Resolved by the requester, not by a decision**: BNP moved
   their RSS links and the feeds are empty until they are fixed (fact 11). **The sources stay in the
   registry.** The only follow-up is external — replace the URLs once BNP's new links are known, which
   is a data edit, not a code change, and is exactly what putting the registry in the database is for.
5. ~~**`rate_per_day` values to seed.**~~ **Resolved by reading the providers' own docs.** The
   figures are marketaux 25/day, guardian 500/day, finnhub 60/min with no daily cap. **newsdata is
   seeded with `rate_per_day = NULL`**, not 200: its unit is credits and it is not verified that one
   request costs one credit, and a wrong allowance is worse than none because the counter would close
   the gate early and look like a dead collector. Its 60-minute cadence is the throttle until the
   credit cost is measured.

---

## Risks

- **The e2e harness breaks** (fact 13). `docker-compose.e2e.full.yml` injects sources by env var; the
  env vars stop being read. Until the stack is seeded, the collector e2e suite collects nothing and
  `collector-real-feeds.spec.ts` fails on an empty `articles` table. **This is the first thing to
  fix, not the last.**
- **A missing key moves from startup to per-cycle.** Today `NewsReaderBuilder.Build` throws while DI
  resolves, so a misconfigured deployment fails immediately and visibly. With providers in the DB, a
  row naming an unset env var would throw *per source, per cycle* — 7 logged failures every 6 hours
  instead of one at boot. The design must convert that into a skipped source with a loud log, which
  is a **behavior change** from today's fail-fast.
- **A disabled or deleted source leaves its `source_cache` row behind.** Harmless (the row is keyed by
  URL and never read for a source that no longer exists), but it accumulates. Not worth a cascade
  today; worth naming.
- **Two replicas re-read the registry independently.** The usage counter is in Postgres, so the
  allowance is shared; the cadence anchor is in `source_cache`, so it is shared too. This is
  actually *better* than the config version, which could not coordinate at all.
- **The DDL is mirrored in two files.** A table added to `docker/init-db.sql` and forgotten in
  `k8s/10-postgres.yaml` leaves the manifest carrying a schema it does not have. Latent today (the
  manifest has never run), and the repo has already paid for this once.

## Hors périmètre

- The admin console UI (open decision 1).
- Migrating `source_cache` off `source_url` as its key.
- Changing the global polling interval, the 429 backoff, or `SourceConfig.RateLimit`'s meaning.
- The Market collectors — untouched.
- Syncing the configmap as a *fix*: this design ends the class of drift by having one list, but the 39-URL
  divergence still needs a human to pick a winner (open decision 4).