# Collector registry in the database — implementation plan

Date: 2026-12-22 · Spec : [`2026-12-22-news-source-cadence-design.md`](./2026-12-22-news-source-cadence-design.md)
· Status: **DRAFT — not executed past Phase 0.**
· **Amended 2026-12-22 (3rd):** the registry is **shared with Market**, not a parallel
  `collector_provider` pair. That reverses the previous draft and changes Phases 1-3 entirely.

Decided by the requester 2026-12-22:
- cadence unit is **per provider** (the API key is the quota unit); the mechanism applies to **every
  source type**; scope is the **collector only** for the frontend items in `SPEC.md` §5.5;
- **providers AND sources move into the database**, mirroring the market pattern;
- the collector **re-reads the registry each cycle**;
- **attempts are counted** per provider per day, like `market_provider_usage`;
- **ONE shared registry for both services** — Market's admin console is the NetJournal admin console,
  because Market is part of NetJournal;
- **marketaux `limit=50` → `limit=3`** (the free tier returns 3 articles per request) — **done**;
- the 32 BNP feeds are **regrouped as `bnp-rss`**, and they **stay** (BNP moved their RSS links; the
  feeds are empty pending an upstream fix).

**Legend**: ✅ à faire · 🔴 test d'abord (TDD) · 🟢 implémentation · 🧪 validation.

**Estimated size**: measured, not guessed — **1 genuinely new table**, 1 new column, **12 files** to
move the provider concern into `Shared`, plus the loading/gate/seed work. The previous draft's
"3 tables / 2 repositories" is dead; two of those three tables already exist.

---

## Already built (committed `78c5334`, green)

- `SourceConfig.CadenceMinutes`
- the `ConditionalFetcher` anchor: 2xx and 304 anchor `next_attempt_at` instead of clearing it;
  a 429 persists the later of `Retry-After` and the cadence; a scheduled skip no longer logs "cooldown"
- 4 new tests — `NetJournal.Collector.Unit.Tests` was **62/62** at commit time

Note: `System.Math` has **no `DateTime` overload**, so the 429 branch compares rather than calling
`Math.Max`. Do not repeat the earlier plan's "one `Math.Max`".

---

## Phase 0 — Cadrage

### T0.1 ✅ The quota numbers are now verified, not aggregated

Read off each provider's **own** documentation on 2026-12-22. Two of the earlier aggregator figures
were **wrong** and the design was sized against them:

| provider | per min | per day | per month | articles/req | source |
|---|---|---|---|---|---|
| marketaux | — | **25** | — | **3** | marketaux.com/pricing |
| finnhub | **60** | — | — | — | finnhub.io/pricing (+30 calls/sec, all plans) |
| guardian | **1 call/sec** | **500** | — | — | open-platform.theguardian.com/access/ |
| newsdata | 30 credits / 15 min | **200 credits** | — | 10 max | newsdata.io/documentation/api-rate-limit |

Corrections: marketaux is **25/day, not 100** (4× tighter); guardian is **500/day, not the disputed
100**. Neither publishes a monthly figure.

### T0.2 ✅ Cadence values — proposed from the real caps

Rule: ≤ 25% of the real published daily cap, rounded **up** (longer = safer).

| provider | real cap | sources | cadence | calls/day | share |
|---|---|---|---|---|---|
| marketaux | 25/day | 2 | **480 min** | 6 | 24% |
| guardian | 500/day | 2 | **30 min** | 96 | 19% |
| newsdata | 200 credits/day | 2 | **60 min** | 48 | 24% |
| finnhub | no daily cap (60/min) | 1 | **60 min** | 24 | n/a |

The anchor is a **floor, not a ceiling**: a cadence longer than the global poll still throttles, so
marketaux at 480 min is fetched every 8 h even though the global poll is 6 h. At 6 h it would be 32%
of a 25/day cap.

### T0.3 ✅ Confirm the working tree

`git status` — branch `feat/market-admin-console`, large uncommitted diff. Stage only this change.

---

## Phase 1 — Schema

### T1.1 🟢 ONE new table: `collector_source`

Per the design's §Design. `provider_id REFERENCES market_provider(id)` — the registry is shared, so
the new table points at it rather than duplicating it.

### T1.2 🟢 ONE new column: `market_provider.cadence_minutes`

Nullable, so no existing row changes meaning. **Do not add `key_env`** — `auth_header` already stores
the env var NAME and that rule is not to be forked.

### T1.3 🟢 Both DDL files

`docker/init-db.sql` **and** `k8s/10-postgres.yaml`. The manifest has never been applied, so a
divergence there is latent rather than live — but commit `254c83d` exists to fix exactly this
omission, so keep them in step.

### T1.4 🧪 Validation

`docker compose -f docker-compose.dev.yml up -d postgres`, then `\d collector_source`.

---

## Phase 2 — Move the provider concern into `Shared`

**This is the structural cost of a shared registry and it was not in the previous draft.**

`MarketProvider`, `IMarketProviderRepository` and `IMarketProviderUsageRepository` are referenced by
**12 files**, all inside `NetJournal.Market` and its two test projects. **No other project references
`NetJournal.Market`** — so the Collector cannot reuse them as they stand, and must not take a project
reference to a sibling service.

### T2.1 🟢 Move the three types to `NetJournal.Shared`

Namespace and `using` changes only — **no behaviour change**. Market keeps working; the Collector gains
access to the same registry and the same counter.

### T2.2 🧪 Validation

`dotnet test src/backend/` — the Market suites must be unchanged in count and green. A rename that
breaks Market's quota gate is the failure this phase exists to catch.

---

## Phase 3 — The source repository

### T3.1 🟢 `CollectorSource` entity + `ICollectorSourceRepository` + Postgres implementation

Shaped after the market repositories. **I1**: Npgsql and Dapper stay confined to the repository.

### T3.2 🟢 Read `source_cache.updated_at`

`CacheRow` gains the column; `SourceCacheEntry` gains the field. Its doc-comment must say the value is
**last write, not last success** — a 304 and a 429 both bump it.

---

## Phase 4 — Registry loading (the lifecycle change)

### T4.1 🟢 `Program.cs`

Delete the `Collector:Sources` binding (`:60`) and the per-source `ISourceReader` singletons
(`:61-65`). Register the source repository. The four `ISourceReaderBuilder` singletons and
`ISourceReaderFactory` stay.

### T4.2 🔴 The handler reads the registry per cycle (TDD)

- `DisabledSource_ShouldNotBeFetched`
- `SourceFromDatabase_ShouldReachTheReader_WithItsCadence`

### T4.3 🔴 A missing key skips the source, loudly (TDD)

**A behavior change from today**: a missing key currently throws while DI resolves, so a misconfigured
deployment fails at boot and is visible. With providers in the DB it would throw *per source, per
cycle*. Converting it to a skipped source with a loud log is deliberate.

---

## Phase 5 — `NewsReaderBuilder`

### T5.1 🟢 The provider table comes from the DB

**`NewsShape` stays in code** — it is field names read off live APIs, and a wrong value typed into a
console would silently empty the corpus rather than fail. An unlisted provider still throws.

### T5.2 🟢 The cadence reaches the fetcher

`CadenceMinutes = source.CadenceMinutes ?? provider.CadenceMinutes`. The `with` must not put the
cadence, and still must not put the API key, into `config.Url` — that value is the `source_cache` key
and is printed in every log line.

---

## Phase 6 — Quota gate

### T6.1 🔴 Count the attempt before the request (TDD)

`RecordCall_ShouldHappenBeforeTheRequest`: a 404 or a 429 still costs its allowance. This is the
Market lesson and the reason the counter is not derived from successes.

### T6.2 🔴 The allowance closes the gate (TDD)

`DailyAllowanceSpent_ShouldSkipSource_WithNoHttp`: `rate_per_day` set and today's count at or above it
→ skip with `CooldownActive`, anchored to the next GMT midnight, **no HTTP**.

### T6.3 🟢 The gate itself

Because the counter is shared, a provider used by both services is spent from **one** daily allowance.
That is the guarantee the requester asked for, and it falls out of sharing the table.

---

## Phase 7 — Seed

### T7.1 🟢 Three new provider rows + finnhub's limits

marketaux, guardian, newsdata into `market_provider`. **finnhub is already there**
(`docker/seed-market.sql:56`) as `enabled = FALSE` with `NULL` limits — fill in 60/min and decide
whether the Collector's use flips it to `TRUE`.

**`bnp-rss` is a provider row** with `auth_header = NULL` and no quotas, referenced by the 32 BNP
feeds — the shape `market_provider` already gives `frankfurter` and `yahoo`.

Follow `docker/seed-market.sql`'s conventions: a header comment recording each quota's provenance and
date, `ON CONFLICT (name) DO NOTHING`, and the note that it is applied separately because
`init-db.sql` does not re-run on an existing volume.

### T7.2 🟢 Seed the 55 sources

The list in `appsettings.Development.json` becomes rows. Then bring `k8s/01-configmap.yaml` in line —
it loses its 184 `COLLECTOR__SOURCES__*` lines. That manifest has never been applied, so this is
housekeeping on an unapplied file, not a migration.

**The BNP feeds stay.** They are empty because BNP moved their RSS links, not because our config is
wrong. Replacing those URLs once BNP's new links are known is a **data edit**. Do not delete the 32
sources to make the logs quieter.

---

## Phase 8 — The e2e stack (breaks if skipped)

### T8.1 🟢 Seed the sources the e2e suite asserts on

`docker-compose.e2e.full.yml:113-148` injects 9 sources by **environment variable**. Those env vars
stop being read, so the 9 must become seeded `collector_source` rows whose `Name` still satisfies
`tests/e2e/collector-real-feeds.spec.ts:66-69`.

**Ordering matters**: this must land in the same change as T4.1, or the branch carries a collector that
collects nothing and an e2e suite that fails on an empty `articles` table.

---

## Phase 9 — Admin console

### T9.1 ✅ Decide, then build

Market's console already has `features/providers`. It gains a view of which collector sources use each
provider. **The split is derived, not a column** — a provider cannot carry a `kind` of `market` or
`news` because finnhub would need to be both; which providers serve which purpose falls out of
`market_instrument.provider_id` vs `collector_source.provider_id`.

Whether that is a second section or a column on the existing one is a UI decision. **Not started.**

---

## Phase 10 — Docs & clôture

### T10.1 ✅ `SPEC.md`

§4.1 records the registry and the quota gate; §5.4 gap 27 moves from designed to implemented; **gap 1
is closed by this change** (one list) — say which; §6 records what was actually run.

### T10.2 ✅ `PROGRESS.md`

What was executed, test counts as printed, and that **no e2e suite exercises the cadence itself**.

---

## Risques & points de vigilance

- **The e2e harness is the first casualty, not the last.** Phase 8 is not polish.
- **Moving Market's provider types is a rename across 12 files.** Behaviour must not change; Phase 2's
  validation exists to prove it.
- **A missing key changes from fail-fast at boot to a per-cycle skip** — quieter by design, so the log
  must be loud enough to notice.
- **marketaux is the binding constraint at 25/day.** Seeding it from the old aggregator figure (100)
  would allow 4× its real cap and the counter would never close before the provider bans the key.
- **`updated_at` is last *write*, not last *success*.**
- **At the current dev cadence the cadence alone changes nothing.** Dev polls at 6 h. The value is that
  shortening the global interval can no longer multiply free-API calls.
- **Do not widen `SourceConfig.Provider`** beyond `Type = "news"`.

## Hors périmètre

- The admin console UI until T9.1 is decided.
- Migrating `source_cache` off `source_url` as its key.
- Changing the global polling interval, the 429 backoff, or `SourceConfig.RateLimit`'s meaning.
- The Market collectors' own scheduling — they already anchor `NextAttemptAt`.
- The frontend items in `SPEC.md` §5.5.