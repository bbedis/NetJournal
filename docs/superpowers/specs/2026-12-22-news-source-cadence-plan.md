# Collector registry in the database — implementation plan

Date: 2026-12-22 · Spec : [`2026-12-22-news-source-cadence-design.md`](./2026-12-22-news-source-cadence-design.md)
· Status: **DRAFT — not executed past Phase 0.**
· **Amended 2026-12-22 (2nd):** the previous version of this plan (4 phases, "~15 lines across 3 files
  + 9 tests", *"no new table"*) is **dead**. The requester redirected the scope to a database-backed
  registry with quota accounting. Phases 1-4 of the old plan are gone; the one piece that survives is
  recorded below.

Decided by the requester 2026-12-22:
- cadence unit is **per provider** (the API key is the quota unit);
- the mechanism applies to **every source type**;
- scope is the **collector only** — the frontend items in `SPEC.md` §5.5 are not part of this;
- **providers AND sources move into the database**, mirroring `market_provider`;
- the collector **re-reads the registry each cycle**;
- **attempts are counted** per provider per day, like `market_provider_usage`.

**Legend**: ✅ à faire · 🔴 test d'abord (TDD) · 🟢 implémentation · 🧪 validation.

**Estimated size**: this is a sprint, not a patch — 3 tables, 2 DDL mirrors, 2 repositories, a
lifecycle change in `Program.cs` + `CollectArticlesHandler`, a reworked `NewsReaderBuilder`, a quota
gate in `ConditionalFetcher`, and a re-seeded e2e stack. **Do not estimate it in lines.** The old
estimate was wrong by an order of magnitude and is not repeated here.

---

## Already built (green, before the redirect)

Kept as-is — the mechanism is orthogonal to where configuration lives:

- `SourceConfig.CadenceMinutes` (`Domain/ValueObjects/SourceConfig.cs`)
- the `ConditionalFetcher` anchor: 2xx and 304 anchor `next_attempt_at` instead of clearing it;
  429 persists the later of `Retry-After` and the cadence; a scheduled skip no longer logs "cooldown"
- 4 new tests — `ConditionalFetcher.Unit.Tests` was **62/62 green** at the moment of the redirect

Correction to the old plan, recorded so it is not repeated: it said the 429 branch would take the
later of the two values with *"one `Math.Max`"*. **`System.Math` has no `DateTime` overload** — the
code did not compile. It is a comparison now.

---

## Phase 0 — Cadrage (blocking)

### T0.1 ✅ Resolve the five open decisions

The design lists them; none may be assumed. The two that block code:

- **Open decision 3 — the cadence values.** No number is decided. With `rate_per_day` counted, the
  cadence is a freshness choice, not a quota calculation. *The old 360-min proposal and the
  per-provider spread are both void.*
- **Open decision 5 — the `rate_per_day` values to seed.** Seeding a wrong allowance is worse than
  seeding none: the counter would close the gate early and silently. Guardian's published figure is
  disputed (100 vs 500/day) and newsdata's unit is credits, not requests, unverified.

The others do not block Phase 1. **Open decision 4 is resolved** (the requester, 2026-12-22: BNP moved
their RSS links, the feeds are empty pending a fix, and **the sources stay** — replacing the URLs later
is a data edit). The admin console and the repository location are free choices.

### T0.2 ✅ Confirm the working tree

`git status` — branch `feat/market-admin-console` with a large uncommitted diff. Nothing else should
be staged with this change.

---

## Phase 1 — Schema

### T1.1 🟢 `docker/init-db.sql` — three tables

`collector_provider`, `collector_provider_usage`, `collector_source` per the design's §Design.
`source_cache` gains **nothing**.

### T1.2 🟢 `k8s/10-postgres.yaml` — the same DDL, mirrored

**Not optional, but weigh it.** The two files are mirrors (the k8s file says so at line 39, and commit
`254c83d` exists to fix exactly this omission for the market tables). Only `docker/init-db.sql` is
*exercised* — the manifest has never been applied to any cluster — so a divergence here is latent, not
a live outage. Keep them in step anyway; the repo has already paid for it once.

### T1.3 🧪 Validation

`docker compose -f docker-compose.dev.yml up -d postgres` then `\d collector_source` — or simply
`psql -c '\d collector_provider'`. A table that does not create is the cheapest failure to find now.

---

## Phase 2 — Domain & abstractions

### T2.1 🟢 Entities

`CollectorProvider` and `CollectorSource` records in
`NetJournal.Collector/Domain/Entities`, shaped after `MarketProvider` (which carries
`Id, Name, BaseUrl, AuthHeader, RatePerMin, RatePerDay, RatePerMonth, Enabled`).

`CollectorProvider.KeyEnv` stores the **env var name**, never a key value — the rule
`market_provider.auth_header` follows and the rule `NewsReaderBuilder` already obeys.

### T2.2 🟢 Repository interfaces

`ICollectorProviderRepository`, `ICollectorSourceRepository`, `ICollectorProviderUsageRepository` in
`NetJournal.Collector/Domain/Abstractions`, mirroring Market's three. `IMarketProviderUsageRepository`
is the template: `CountCallsAsync(providerId, from, to)` and `RecordCallAsync(providerId, day)`, with
the *"BEFORE issuing the request"* contract in its doc-comment.

---

## Phase 3 — Infrastructure (Npgsql confined here)

### T3.1 🟢 The three repositories

`NetJournal.Collector/Infrastructure/Repositories`, shaped after
`PostgresMarketProviderRepository` / `PostgresMarketProviderUsageRepository`. **I1**: Npgsql and
Dapper appear here and nowhere else in the collector.

`RecordCallAsync` is an upsert on `(provider_id, usage_date)` — `ON CONFLICT ... DO UPDATE SET calls =
calls + 1`.

### T3.2 🟢 Read `source_cache.updated_at`

`SourceCacheRepository.CacheRow` gains the column and `SourceCacheEntry` gains the field
(`NetJournal.Shared` — the one shared-project edit this change needs). Its doc-comment must say the
value is **last write, not last success**: a 304 and a 429 both bump it.

### T3.3 🔴 Integration tests

`NetJournal.Collector.Integration.Tests` — does that project exist? **Check before writing.** The
counter's upsert and the source listing are the two worth covering against a real Postgres;
`NetJournal.Shared.Integration.Tests/SourceCacheRepositoryTests.cs` is the precedent.

---

## Phase 4 — Registry loading (the lifecycle change)

### T4.1 🟢 `Program.cs`

Delete the `Collector:Sources` binding (`:60`) and the per-source `ISourceReader` singletons
(`:61-65`). Register the three repositories. The four `ISourceReaderBuilder` singletons and
`ISourceReaderFactory` stay.

### T4.2 🔴 `CollectArticlesHandler` — read the registry per cycle (TDD)

`IEnumerable<ISourceReader>` → `ICollectorSourceRepository` + `ICollectorProviderRepository`; build a
reader per enabled source through the existing factory. Tests first:

- `DisabledSource_ShouldNotBeFetched`
- `SourceFromDatabase_ShouldReachTheReader_WithItsCadence`

### T4.3 🔴 A missing key skips the source, loudly (TDD)

`ProviderWithoutKey_ShouldSkipTheSource_WithALoudLog`. **This is a behavior change from today**: a
missing key currently throws while DI resolves, so a misconfigured deployment fails at boot and is
visible immediately. With providers in the DB it would throw *per source, per cycle*. Converting it to
a skipped source with a loud log is deliberate, and it must be a decision, not a side effect.

---

## Phase 5 — `NewsReaderBuilder`

### T5.1 🟢 The provider table comes from the DB

`Providers` static dictionary → repository lookup. **`NewsShape` stays in code** — it is field names
read off live APIs, and a wrong value in a console would silently empty the corpus rather than fail.
An unlisted provider still throws (`UnknownProvider_ShouldThrow` keeps passing).

### T5.2 🟢 The cadence reaches the fetcher

`CadenceMinutes = source.CadenceMinutes ?? provider.CadenceMinutes`. The `with` must not put the
cadence, and still must not put the API key, into `config.Url` — that value is the `source_cache` key
and is printed in every log line.

### T5.3 🔴 Tests

`UnknownProvider_ShouldThrow` and `MissingKey_ShouldThrowNamingTheEnvVar` must be restated against the
DB-backed table. `Key_ShouldReachTheRequest_ButNeverTheCacheKey` must keep passing unchanged — it is
the guard on the credential rule.

---

## Phase 6 — Quota gate

### T6.1 🔴 `ConditionalFetcher` — count before the request (TDD)

`RecordCall_ShouldHappenBeforeTheRequest`: a 404 or a 429 still costs its allowance. This is the
Market lesson (`IMarketProviderUsageRepository`'s doc-comment) and it is the reason the counter is not
derived from successes.

### T6.2 🔴 The allowance closes the gate (TDD)

`DailyAllowanceSpent_ShouldSkipSource_WithNoHttp`: `rate_per_day` set and today's count at or above
it → skip with `CooldownActive`, anchored to the next GMT midnight, **no HTTP**.

### T6.3 🟢 The gate itself

Beside the cadence anchor already built. A provider row can then stop collection with no cadence
arithmetic at all, and the cadence stays a freshness knob rather than the only thing between us and a
banned key.

---

## Phase 7 — The e2e stack (breaks if skipped)

### T7.1 🟢 Seed the sources the e2e suite asserts on

`docker-compose.e2e.full.yml:113-148` injects 9 sources by **environment variable**
(`Collector__Sources__Count=9` + 36 lines). Those env vars stop being read. The 9 must become seeded
`collector_source` rows, with `Name` values that still satisfy
`tests/e2e/collector-real-feeds.spec.ts:66-69` (`SELECT DISTINCT source_name FROM articles`).

**Ordering matters**: this must land in the same change as T4.1, or the branch carries a collector
that collects nothing and an e2e suite that fails on an empty `articles` table.

### T7.2 🟢 Seed the source list

The **55 sources in `appsettings.Development.json`** (48 rss + 7 news) become rows. That is the list
that runs: `docker-compose.dev.yml` injects no `Collector__Sources__*` of its own. Then bring
`k8s/01-configmap.yaml` in line — it loses its 184 `COLLECTOR__SOURCES__*` lines and, with the
registry in the database, has nothing left to carry.

**This is a sync, not a migration.** Per the requester (2026-12-22), *"dev = prod for now"* and the k8s
manifest is *"set like dev"* — there is one environment, and the configmap is a stale mirror of it
(behind by the 7 news sources and the BNP URL spelling), never having been applied to a cluster.

**The provider half is not a question**: four `collector_provider` rows, seeded once, wherever a source
names one.

**The BNP feeds stay.** They are empty because BNP moved their RSS links, not because our config is
wrong — verified 2026-12-22: the path BNP's own site publishes returns an empty `<channel>` with no
items, in both language trees. Replacing those URLs once BNP's new links are known is a **data edit**,
which is the point of the registry. Do not delete the 32 sources to make the logs quieter.

---

## Phase 8 — Docs & clôture

### T8.1 ✅ `SPEC.md`

§4.1 records the registry and the quota gate; §5.4 gap 27 moves from designed to implemented and
records the scope redirect; gap 1 (the drift) is **closed by this change**, not fixed — say which;
§6 records what was actually run.

### T8.2 ✅ `PROGRESS.md`

What was executed, test counts as printed, and the fact that **no e2e suite exercises the cadence
itself** (the e2e stack configures no news sources). Do not write that it was verified end-to-end
unless it was.

### T8.3 🧪 Optional, only if a dev stack is brought up

Bring the stack up and confirm in the logs that a news source is skipped on the second cycle while the
RSS feeds keep polling, and that `collector_provider_usage` increments. **This spends real provider
quota and needs the keys in a gitignored `.env`.** Skip it rather than fake it.

---

## Risques & points de vigilance

- **The e2e harness is the first casualty, not the last.** Phase 7 is not polish; without it the
  branch has a collector that collects nothing.
- **A missing key changes from fail-fast at boot to a per-cycle skip.** That is a real behavior
  change (T4.3) and it makes a misconfiguration *quieter*. The log must be loud enough to notice.
- **Seeding a wrong `rate_per_day` closes the gate early and looks like a dead collector.** Guardian's
  figure is disputed and newsdata's unit is unverified. Seeding `NULL` (no allowance) is the safe
  default; seeding a guessed number is not.
- **The DDL lives in two mirrored files.** T1.2 is not optional.
- **At the current dev cadence the cadence alone changes nothing.** Dev already polls at 6 h, so a
  news source is fetched 4×/day before and after. The value is that shortening the *global* interval —
  which `docker-compose.e2e.full.yml:154` already does, to 10 minutes — can no longer multiply
  free-API calls. Do not claim a visible improvement from a dev `up`; there is none.
- **Two sources on one key still make two calls per window.** The cadence is per-source (what the
  existing schema gives us); the *allowance* is per-provider (what the quota unit implies) and is
  enforced by the counter, which is shared across replicas. That combination is the answer to the
  rejected key-level anchor row.
- **`updated_at` is last *write*, not last *success*.** An operator reading it as "last collected
  successfully" will be wrong after any 304 or 429.
- **Do not widen `SourceConfig.Provider`** beyond `Type = "news"` — that would change behavior for the
  48 RSS feeds.

## Hors périmètre

- The admin console UI for the collector registry (open decision 1) — Market's is on this branch; a
  second is separate work.
- Migrating `source_cache` off `source_url` as its key.
- Changing the global polling interval, the 429 backoff, or `SourceConfig.RateLimit`'s meaning.
- The Market collectors — untouched.
- The frontend items in `SPEC.md` §5.5.