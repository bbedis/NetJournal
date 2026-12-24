# Market intelligence — financial data collection + AI-written articles — design

Date: 2026-12-15 · Status: **APPROVED — IMPLEMENTED** (Phases 1–6 ; déploiement Phase 7
partiel : `docker/Market.Dockerfile` seul, pas de `MarketAdmin.Dockerfile` ni de manifests
k8s Market). Reste ouvert : Phase 7 (k8s, configmap, pipeline) et le spike qualité T5.4.
Détail tâche par tâche : [`plan`](./2026-12-15-market-intelligence-plan.md).
Les 3 runmodes (`collect`/`articles`/`api`) partagent l'image `netjournal-market` ;
`market-admin` est une app Angular séparée, pas un runmode.

Two features in one spec because feature 2 consumes feature 1's data:

- **F1 — Market data collection**: quotes for company stocks, world market indices, and
  commodities (oil, gold) from free platforms, stored in PostgreSQL, managed through a
  management API and a **separate admin Angular app**, collected by a **K8s CronJob**.
- **F2 — AI financial articles**: daily French long-form articles ("why oil/gold went
  up/down") written by the local LLM from F1's quotes + the news articles NetJournal
  already collects.

Decisions taken with the user on 2026-12-15: scope = stocks + indices + commodities;
placement = new service `NetJournal.Market`; admin UI = separate app (`market-admin`);
F2 = **French AND English** (bilingual), LM Studio `gpt-oss-20b`, daily schedule.
Deployment artifacts (docker, k8s yaml, CronJobs, azure-pipelines) are part of this
spec — §7. All open questions answered by user 2026-12-15 — see §9 decisions log.

---

## 1. Free-platform research (what we may legally/freely use)

Verified against provider pages on 2026-12-15 (WebFetch); numbers quoted from those pages.
**Unverified** rows are commonly cited but their pages were blocked/JS-rendered — do not
build on them without re-checking.

| Platform | Free limit (verified) | Coverage (verified) | Commercial use | Source |
|---|---|---|---|---|
| **Frankfurter** | No quota ("no monthly or daily caps"), abuse rate-limit only; **no API key** | 219 currencies + 39 assets incl. **gold XAU, silver XAG**, platinum/palladium, BTC/ETH reference rates; central-bank reference rates; history to 1948 (USD); JSON/CSV | **Yes, including paid products** | https://frankfurter.dev/docs/ |
| **EODHD** | **20 API calls/day + 20/min** (+500 welcome bonus); resets midnight GMT | **Global stocks, ETFs, forex, crypto, indices AND commodities (energy, metals)**; EOD prices, 1-yr history, 15-min delayed quotes | Not stated on page | https://eodhd.com/pricing |
| **Twelve Data** | **8 credits/min, 800 credits/day** (only free tier with a daily cap) | Real-time **US** equities/ETFs, forex, crypto; 3 exchanges; **commodities NOT included**; 100+ indicators | **"Basic is not licensed for commercial use"** | https://twelvedata.com/pricing |
| **Alpha Vantage** | **25 requests/day** | US-focused equities, forex | Not stated | https://www.alphavantage.co/premium/ |
| **Tiingo** | Starter free: **1000 calls/day, capped 50/hour, 500 unique symbols/month**; "Internal Use Only" | Global equities (US+China stocks) + ETFs/mutual funds, 30+ yrs history; indices/forex/commodities **not mentioned** on page | Internal use only | https://www.tiingo.com/pricing |
| **Marketstack** | **100 requests/month** ("free forever") | EOD stocks + exchanges/currencies reference only; indices/commodities/forex NOT on free tier; **non-commercial** | Non-commercial | https://marketstack.com/pricing |
| Finnhub | ❓ commonly cited 30 calls/min — **unverified** (pricing/docs pages did not render numbers, retried 2026-12-15) | ❓ | ❓ | — |
| Financial Modeling Prep | ❓ commonly cited 250 credits/day — **unverified** (HTTP 403, retried 2026-12-15) | ❓ | ❓ | — |
| Polygon.io / massive.com | ❓ free API key exists per page, **no published quota numbers** (retried 2026-12-15) | stocks/options/indices/forex/futures per marketing page | ❓ | https://massive.com/pricing |
| Stooq | ❓ no-key CSV — **unverified** (homepage + ToS returned empty/404, retried 2026-12-15) | indices/commodities/stocks per community reports | ❓ | — |
| Yahoo Finance (unofficial `query1` endpoint) | ❓ **no documented limits, unofficial, no ToS guarantee** — blocking risk | everything incl. `CL=F`, `GC=F`, `^GSPC` | ❌ unofficial | — |

### 1.1 Aggregate quota (why one key is not one symbol)

Free-tier limits are **per API key, not per symbol**: one Twelve Data key's 800 credits
cover AAPL *and* GOOGL and every other symbol in the same call budget — fetching one
symbol never blocks another symbol on the same provider (only the per-minute pacing
applies). The "fetch APPLE → must wait for GOOGLE" experience belongs to the **Collector's
per-source cooldown** (2026-11-18 spec), where a 429 blocks **only that source**, never
the others — the Market scheduler keeps that same isolation (§4). What more free providers
buy is **aggregate quota**: verified free budgets today ≈ Frankfurter (unlimited,
metals/FX) + Tiingo (1000/day) + Twelve Data (800/day) + EODHD (20/day) + Alpha Vantage
(25/day) + Marketstack (100/mo) → a few hundred symbol-refreshes per day is realistic;
100 APIs for 100 symbols is **not** needed.

### 1.2 Consequences for the design

1. **No intraday.** Every verified free source is daily EOD or reference rates. F1 stores
   **one quote per instrument per day** (granularity `daily`). Real-time is out of scope.
2. **Quotas are tiny.** 20–800 requests/day total across all instruments. The instrument
   list must be **quota-budgeted**: the DB stores each provider's limits and the scheduler
   never exceeds them. "Most known enterprises in all countries" must therefore be a
   **curated seed list (~60–120 instruments)**, not an exhaustive universe.
3. **Commodities**: oil (Brent/WTI) is reachable on the free tier via **Yahoo** (superseded
   2026-12-16 — see §1.3; EODHD's commodities endpoint costs 5 calls per request) or
   **EODHD** (20/day). **Gold/silver** via
   **Frankfurter XAU/XAG** (free, no quota). Twelve Data free has **no commodities** and
   its Basic plan is "not licensed for commercial use" — **decision (user, 2026-12-15):
   the project targets free/personal use with no commercial licence, so TD Basic is
   accepted for US equities**; if NetJournal ever monetises, TD must be dropped or paid
   for (recorded here so the constraint is not lost).
4. **Per-request independence** (user requirement): one HTTP request per instrument per
   cycle, isolated try/catch, persisted cooldown — same resilience pattern as the
   Collector's per-source pipeline (source-resilience spec, 2026-11-18).
5. **Provider strategy (user decision 2026-12-15: "every free provider you could find
   with its cron")**: registry holds **all** candidate providers — the six verified ones
   (Frankfurter, EODHD, Twelve Data, Alpha Vantage, Tiingo, Marketstack) seeded
   `enabled=true` (Marketstack's 100/mo budget is tiny — admin may disable it), plus
   Finnhub / FMP / Polygon / Stooq / Yahoo seeded `enabled=false` as placeholders.
   **Updated 2026-12-16 (§1.3): Yahoo and FMP are activated** — their limits and coverage
   were verified from their own pages and by live call. Finnhub / Polygon / Stooq stay
   placeholders (Stooq is not fetchable at all). A
   placeholder is activated only after its real limits are **verified from its own
   pages** and recorded in `market_provider` (rate_per_min/day/month) —
   anti-hallucination rule: no building or enabling on unverified numbers. Provider per
   instrument stays **data, not code** (§3); the scheduler paces every provider by its
   own quota windows (§4).

### 1.3 Verified free-tier coverage (2026-12-16 — re-check after the first live run)

The first live collection run proved the §1.2 assignments wrong for 19 of 27 instruments, so
coverage was re-verified against each provider's own pricing page **and** by a live call with
the project's keys. What follows is what was observed, not what the marketing pages claim.

| Asset class | Free sources that work | Verified how |
|---|---|---|
| Global indices | EODHD `SYMBOL.INDX`, Yahoo (8/8), FMP (6/8) | live: `GSPC.INDX`, `^GSPC`×8, FMP×6 |
| Crude (Brent/WTI) | Yahoo `BZ=F` / `CL=F`; EODHD commodities endpoint at **5 calls per request** | live |
| Metals | Frankfurter (rate is *ounces per USD*), Yahoo `GC=F` / `SI=F` | live |
| US equities | Tiingo, Yahoo, Polygon, Finnhub, Marketstack, FMP, Alpha Vantage | live, prices agree across sources |
| Non-US equities | EODHD (`MC.PA` live-verified), Yahoo (9/9) | live |

Ruled out, with the reason:

- **Stooq** answers with a JavaScript proof-of-work challenge ("This site requires JavaScript
  to verify your browser") — not fetchable programmatically.
- **Alpha Vantage** returns `LVMHF` (US OTC) and `HSBC` (US ADR) where the local listing was
  wanted; its index endpoints are premium ("this is a premium API endpoint").
- **Finnhub** — indices: "Market data subscription required for CFD indices"; Paris/Tokyo:
  "You don't have access to this resource." US equities only.
- **Polygon** and **Marketstack** — US equities only on the free tier.
- **FMP** for commodities and non-US equities — "Premium Query Parameter: Special Endpoint".
  Its old `/api/v3/quote` is retired; `/stable/quote` is the live one.

Cross-validation that makes this trustworthy rather than hopeful: `^GSPC` on 2026-12-15 is
**6893.46** from EODHD, FMP and Yahoo — identical; `AAPL` is **327.68** from Tiingo, Yahoo,
Polygon and Marketstack — identical.

Consequences recorded as decisions (user, 2026-12-16):

1. **Crude moves to Yahoo.** EODHD's commodities endpoint costs 5 calls per request, so
   Brent + WTI would have taken 10 of its 20 daily calls. EODHD goes back to **8/20**, indices
   only. Yahoo is the only source for crude and has **no verified free fallback** — recorded
   as a known single point of failure, not hidden.
2. **Yahoo is unofficial** — no published quota, no SLA, and its terms restrict commercial
   use. It is seeded as a primary *and* a fallback, and nothing depends on it alone.
3. **Every instrument carries an ordered fetch chain** (`market_instrument_source`), because a
   provider that is disabled, out of quota, 429s or 404s must hand the instrument to the next
   source instead of losing the day. `provider_symbol` is stored per row: the same instrument
   is not spelled the same way everywhere.
4. **Quota is counted in HTTP attempts, not quotes** (`market_provider_usage`). A 404 or 429
   still costs the provider its allowance — EODHD's own docs bill 404s — so deriving usage
   from `market_quote.collected_at` made a fully-failed run look like a free day.
5. **Marketstack stays out of every daily chain** at 100 requests/month; it is a monthly
   reference only.

---

## 2. Architecture placement

New service **`NetJournal.Market`** (Web SDK), one project, **run-mode switch** via env
`Market:RunMode`:

| Mode | Runtime | K8s workload |
|---|---|---|
| `api` | long-running HTTP (management + read API) | Deployment |
| `collect` | run one collection pass, exit | **CronJob** (daily) |
| `articles` | run one article-generation pass, exit | **CronJob** (daily, after `collect`) |

One image, three workloads. No MassTransit contracts are introduced (collection is
cron-driven and writes directly to Postgres; F2 reads Postgres) — messaging stays where
it is needed today. If a later feature needs decoupling, add contracts then (I1 keeps
MassTransit as the only messaging abstraction).

Architecture rules inherited (CLAUDE.md / `SPEC.md` I1–I5):

- Postgres confined to repositories: `IMarketInstrumentRepository`, `IMarketQuoteRepository`,
  `IMarketArticleRepository` → Dapper wrappers in `NetJournal.Market/Infrastructure`.
  **No `Npgsql`/`Dapper` using outside wrappers.**
- Each HTTP provider confined behind `IMarketDataProvider` ( implementations
  `FrankfurterDataProvider`, `EodhdDataProvider`, `TwelveDataProvider`, `AlphaVantageDataProvider`
  in `Infrastructure/Market/Providers`). **No `HttpClient`/provider SDK in handlers.**
- CQRS via house `IDispatcher` (no MediatR); commands/queries never exposed as endpoint
  params; `ValidationFilter<T>` + FluentValidation on write endpoints.
- Tests: `NetJournal.Market.Unit.Tests` (TDD+BDD, xUnit, Bogus/NSubstitute/FluentAssertions,
  In-Memory only in tests) and `NetJournal.Market.Integration.Tests` (Postgres via Testcontainers
  or the dev compose stack, as existing Integration.Tests do).
- NuGet: latest, `dotnet add package`, never `Version="*"`.

---

## 3. Data model (all in PostgreSQL — "everything in the database")

Schema added to `docker/init-db.sql` + mirrored in `k8s/10-postgres.yaml` (no migrations
tool exists; same convention as `articles`/`source_cache`).

```sql
-- provider registry: what we may call, how often, quotas (admin-managed)
market_provider (
  id            UUID PK,
  name          TEXT UNIQUE NOT NULL,          -- 'frankfurter' | 'eodhd' | 'twelvedata' | 'alphavantage'
  base_url      TEXT NOT NULL,
  auth_header   TEXT,                          -- env var NAME holding the key (never the key itself)
  rate_per_min  INT,                           -- verified quota, editable by admin
  rate_per_day  INT,
  rate_per_month INT,
  enabled       BOOLEAN NOT NULL DEFAULT TRUE,
  created_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
  updated_at    TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- instrument registry: the curated universe, by geography, with its source + frequency
market_instrument (
  id                UUID PK,
  symbol            TEXT NOT NULL,             -- provider-native symbol ('XAU', 'AAPL', '^GSPC', 'BZ'...)
  name              TEXT NOT NULL,             -- 'Gold', 'Apple Inc.', 'S&P 500', 'Brent Crude'
  kind              TEXT NOT NULL,             -- 'stock' | 'index' | 'commodity'
  continent         TEXT,                      -- 'Africa' | 'Asia' | 'Europe' | 'North America' | 'Oceania' | 'South America' | 'Global' (indices/commodities)
  country           TEXT,                      -- ISO-3166 alpha-2 where applicable ('US', 'FR', 'JP'...); NULL = global
  currency          TEXT,
  provider_id       UUID NOT NULL REFERENCES market_provider(id),
  fetch_frequency   TEXT NOT NULL DEFAULT 'daily',   -- 'daily' | 'weekly' (quota-driven; hourly impossible on free tiers)
  enabled           BOOLEAN NOT NULL DEFAULT TRUE,
  last_fetched_at   TIMESTAMPTZ,
  next_attempt_at   TIMESTAMPTZ,               -- persisted cooldown, same pattern as source_cache
  created_at        TIMESTAMPTZ NOT NULL DEFAULT now(),
  updated_at        TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (provider_id, symbol)
);

-- one row per instrument per day (EOD granularity — see §1.2)
market_quote (
  id             UUID PK,
  instrument_id  UUID NOT NULL REFERENCES market_instrument(id),
  quote_date     DATE NOT NULL,
  open           NUMERIC, high NUMERIC, low NUMERIC, close NUMERIC NOT NULL,
  volume         BIGINT,
  currency       TEXT,
  provider       TEXT NOT NULL,                -- provider name at write time (audit)
  collected_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
  UNIQUE (instrument_id, quote_date)           -- idempotent re-collection (ON CONFLICT DO UPDATE)
);

-- run bookkeeping (cron observability)
market_collection_run (
  id                UUID PK,
  run_mode          TEXT NOT NULL,             -- 'collect' | 'articles'
  started_at        TIMESTAMPTZ NOT NULL,
  finished_at       TIMESTAMPTZ,
  status            TEXT NOT NULL,              -- 'running' | 'succeeded' | 'partial' | 'failed'
  instruments_total INT NOT NULL DEFAULT 0,
  quotes_written    INT NOT NULL DEFAULT 0,
  errors            JSONB NOT NULL DEFAULT '[]'
);

-- F2 output: LLM-written long articles, admin-reviewed.
-- Bilingual: one topic produces one row PER LANGUAGE (fr + en), sharing topic_key.
market_article (
  id             UUID PK,
  topic_key      TEXT NOT NULL,                 -- '{symbol}:{quote_date}' — same topic across languages
  language       TEXT NOT NULL,                 -- 'fr' | 'en' (config-driven list, §6)
  title          TEXT NOT NULL,
  body           TEXT NOT NULL,                 -- markdown, written in `language`
  status         TEXT NOT NULL DEFAULT 'draft', -- 'draft' | 'published' | 'rejected'
  model          TEXT NOT NULL,                 -- e.g. 'gpt-oss-20b'
  instruments    JSONB NOT NULL,                 -- [{instrument_id, symbol, change_pct}] inputs used
  news_refs      JSONB NOT NULL,                 -- [article_id...] of NetJournal articles used as context
  generated_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
  published_at   TIMESTAMPTZ,
  UNIQUE (topic_key, language)                   -- idempotent regeneration guard
);
```

Seed data (committed as SQL, admin-editable afterwards): providers row per platform with
its **verified** quotas (§1) — verified four `enabled=true`, unverified four
`enabled=false` placeholders (§1.2.5); instruments = **the largest list the free
providers can actually serve** (user decision 2026-12-15: "all what you find and all
free provider could get") — big-cap stocks per continent/country (US: AAPL/MSFT/GOOGL/
NVDA/AMZN/META; FR: MC/LVMH, TTE; DE: SAP; NL: ASML; CH: NESN, NOVN; UK: HSBA, RR;
JP: 7203; ...), world indices (^GSPC, ^IXIC, ^DJI, ^FCHI CAC 40, ^GDAXI, ^FTSE, ^N225,
^HSI, ...), commodities (BZ=Brent, CL=WTI via EODHD; XAU, XAG via Frankfurter). The list
is **not** capped at 120: EODHD's 20/day budget rotates through the global list across
days (scheduler §4), TD/AV/Tiingo carry the equity list at their own budgets (Tiingo
1000/day is the largest equity budget), Frankfurter carries metals/FX without quota.
Exact seed list + per-instrument provider assignment agreed in the plan step, bounded by
verified quotas only (§1.1 aggregate ≈ a few hundred symbol-refreshes/day).

---

## 4. F1 — collection pipeline (`collect` mode, K8s CronJob **every 20 minutes**)

User decision (2026-12-15): cron fires **every 20 min**; each run first decides, **per
platform**, whether that platform is authorised to be requested right now (hour/day/
month quota windows). **A platform that is not authorised gets zero requests this run.**
Authorised platforms are fetched **in parallel, one task per platform**; within a task,
instruments go one-request-each under that platform's own pacing. Data granularity stays
daily EOD (§1.2) — the 20-min cadence paces quota and refreshes as soon as a provider
publishes, it does not create intraday data.

**Concurrency is configurable** (user decision 2026-12-15): `Market:MaxParallelFetches`
= number of platforms fetched concurrently — **1 in dev, more in prod** (env-overridable,
same spirit as `Collector:MaxParallelSources`). Implemented with the house pattern:
`Parallel.ForEachAsync` + `SemaphoreSlim` cap (as in `CollectArticlesHandler`).

Per run:

1. Open a `market_collection_run` row (`run_mode='collect'`).
2. **Authorisation per provider** (from `market_provider.rate_per_min|per_day|per_month`):
   - used-today = `market_quote` rows with `collected_at` in the current GMT day +
     failed attempts logged in prior runs' `errors` (counted);
   - used-this-month = same over the current GMT month;
   - authorised = enabled AND remaining day quota > 0 AND remaining month quota > 0.
   Not authorised → provider skipped entirely, no request sent, reason recorded in the
   run row (quotas exhausted / disabled / cooldown).
3. **Select due instruments per authorised provider**: enabled, `next_attempt_at IS NULL
   OR now() >= next_attempt_at`, and the instrument's own `fetch_frequency` due (default
   `daily` — one quote per instrument per day; a provider's daily budget spreads over
   its instrument list, so a large list rotates across days instead of exceeding quota).
   Within a provider, calls are spaced to respect `rate_per_min` (min gap =
   60/rate_per_min seconds).
4. Fan-out: up to `Market:MaxParallelFetches` provider tasks run concurrently; each task
   walks its instruments — **one independent request per instrument**
   (`IMarketDataProvider.GetDailyQuoteAsync`), per-instrument try/catch isolation (one
   429/failure never blocks another instrument, another provider, or the run):
   - success → `INSERT ... ON CONFLICT (instrument_id, quote_date) DO UPDATE` → update
     `last_fetched_at`, set `next_attempt_at = now() + fetch_frequency`;
   - HTTP 429 → persist `next_attempt_at = now() + server delay or provider default`
     (no in-run `Task.Delay` for the wait — same rule as the Collector cooldown);
   - failure → record in run `errors`, bounded cooldown (e.g. 1 h) so a broken provider
     does not burn the whole quota every run.
5. Close the run row (`succeeded` / `partial` / `failed`).

Idempotent: re-running rewrites the same `(instrument, quote_date)` rows and writes zero
duplicates; a run that exceeds no quota can be interrupted and resumed safely.

## 5. F1 — management API (`api` mode) + separate admin app

**`NetJournal.Market` HTTP surface** (all `/api/market/*`). Auth (user decision
2026-12-15): **no auth in Development** — the API runs open locally; outside Development
the `X-API-Key` header (fixed-time compare, same pattern as `NetJournal.Search`) is
required and `Authentication:ApiKey` must be configured:

- `GET/POST/PUT/DELETE /api/market/providers` — CRUD provider registry (quotas editable).
- `GET/POST/PUT/DELETE /api/market/instruments` — CRUD instruments (kind, continent,
  country, provider, frequency, enabled); `POST /api/market/instruments/{id}/test` —
  one live fetch to validate symbol/provider before enabling.
- `GET /api/market/instruments/{id}/quotes?from&to` — quote history.
- `GET /api/market/runs` — collection-run history (status, counts, errors).
- `GET /api/market/articles` + `POST /api/market/articles/{id}/publish|reject` — F2 review.
- `POST /api/market/collect/trigger` — manual run (useful in dev; same pipeline as CronJob).

**Admin app** (user decision 2026-12-15: name = **market-admin**): new Angular project
`src/frontend/netjournal-market-admin`, image `netjournal-market-admin` (same Angular 21
version, standalone components, signals — mirror netjournal-app conventions). Sections:
Providers, Instruments (filter by kind/continent/country, enable toggle, test-fetch),
Quotes (chart/table per instrument), Runs, Articles (draft review → publish/reject,
FR/EN tabs per topic). Auth: **none in dev** (matches the open API above); in prod the
app sends `X-API-Key` from its environment — **no user login in this spec**; a real
login is a later feature.

CORS: `Market:Cors__AllowedOrigins` includes the admin app origin.

## 6. F2 — AI article generation (`articles` mode, daily K8s CronJob) — bilingual FR + EN

1. Pick candidates: instruments with a quote for the target date whose **absolute daily
   change ≥ threshold** (default 2 %, configurable `Market:Articles:MinChangePct`),
   commodities and indices first (user's examples: oil, gold).
2. Gather context from **existing data only**:
   - the instrument's quote history (e.g. 30 days) — numbers;
   - recent NetJournal `articles` mentioning the instrument's company/name or matching
     tags (Postgres query on `articles.metadata`/title) — headlines as context.
3. **Languages**: config `Market:Articles:Languages` (CSV, default `fr,en`). For each
   candidate topic and each language, one LLM pass produces one `market_article` row;
   both rows share `topic_key = '{symbol}:{quote_date}'` and `UNIQUE(topic_key, language)`
   makes regeneration idempotent. Each language is written **in its own language**
   (French prompt → FR row; English prompt → EN row) — not translated from one another,
   so each version cites the same figures but reads natively.
4. Prompt per language: role (financial journalist), strict rules — *use only the
   figures and headlines provided; invent no numbers, no events, no sources*; structure
   (titre/chapeau, facteurs de hausse/baisse, contexte, limitations); length
   ~600–1200 words; mandatory disclaimer that this is not investment advice.
5. Call the LLM through the **same stack as the Annotator** (OpenAI SDK against
   `Llm:Endpoint`, LM Studio `gpt-oss-20b`, text mode — gpt-oss rejects
   `response_format`; retry on empty output, `Llm:MaxAttempts`/`Llm:RetryDelayMs`).
   Client wrapper lives in `NetJournal.Market/Infrastructure/Llm` (or a Shared
   `ILlmClient` if we promote it — plan-step decision; F1 must not duplicate the
   Annotator's client if sharing is cleaner).
6. Persist each row with `status='draft'`, `model`, and full provenance (`instruments`,
   `news_refs`) so every figure is traceable to input rows.
7. Admin reviews in the admin app **per language** (FR/EN tabs on the same topic) →
   `published` / `rejected`. **Nothing is published automatically.**

**Anti-hallucination invariant (F2)**: the article body may contain only numbers present
in the provided context. A post-generation check extracts numeric tokens from the body and
flags the article `draft — unverified figures` (stored in run errors / article metadata)
when a number cannot be traced to the inputs. This is a review aid, not a guarantee.

**Known caveat (accepted by user)**: `gpt-oss-20b` is a small local model — long
analytical French articles may be shallow. The plan includes a quality spike (generate
2–3 samples for Brent and XAU, user reviews) before the CronJob is wired.

### 6.1 Quality benchmark — BNP Paribas Economic Research (fetched 2026-12-16)

Reference point requested by the user: `https://economic-research.bnpparibas.com/en`.
Findings below are **what the fetched pages actually showed**; anything not visible in
the capture is marked as unknown (see *Limits* at the end). No article text was guessed.

**What the site is.** An in-house bank research unit, not journalism. Institutional
research for professional readers (asset/portfolio managers, strategists, treasury,
policy officials). Bilingual FR/EN, RSS, per-topic newsletters, PDF download and a
text-to-speech player on every article.

**Product families (verified from the nav + dated items):**

| Family | Cadence | Format observed |
|---|---|---|
| Eco Week | weekly, dated | cyclical digests: *EcoNews*, *Markets Overview* |
| Eco Perspectives / Eco Flash / Eco Insight | cyclical + non-cyclical | thematic essays, country analyses |
| Scenario and forecasts (nowcasts) | dated editions, cadence not stated on page | GDP nowcast per economy, chart + short prose |
| Charts of the Week | weekly | single-figure question → answer |
| Eco Charts, Pocket Atlas, reference data | reference | indicator tables |
| EcoTV, Macro Waves (podcast), Inflation Tracker | multimedia | video / audio / tracker |

**Article anatomy (consistent across every item seen):**
publication date, named author, one-line teaser (1–3 sentences), reading-time label,
topic + country tags, PDF, share widgets. Headlines often follow a `Country | Subject`
pattern.

**The three recurring shapes we should imitate:**

1. **Digest (EcoNews, ~11 min read)** — organised *geographically*, nested:
   ADVANCED ECONOMIES (EU → Eurozone → France, Germany, Italy → UK, US, Japan) then
   EMERGING ECONOMIES, then COMMODITIES, then a forward calendar. Each entry is a bolded
   mini-headline plus a bolded one-line takeaway, then 1–3 short paragraphs of ~60–120
   words of figures. Ends not with a conclusion but with a **"To watch:"** calendar of
   ~8 upcoming releases, plus an abbreviation key (y/y, m/m, bp, pp).
2. **Single-figure essay (Charts of the Week, ~4 min)** — opens with the number and
   answers its own question immediately (*"€215 billion: this is the record amount…"*
   → *"does this flow back into the EU? Not really."*), then a **methodology section**
   that states openly why the figure had to be reconstructed, chart credit line naming
   every upstream source plus `BNP Paribas estimates`.
3. **Thematic note (Eco Week, ~9 min, ~900 words)** — three headed sections building
   benefits → costs → synthesis. Every number carries a source *and* a sample/period
   (*122 countries with a numerical rule by end-2024, of which 85 EMDEs*; *"1.3% of trend
   GDP after five years"*; premia *down ~30 bps after six months, 75 bps after a year*).
   Footnotes carry methodological caveats, including endogeneity bias. No forecasts, no
   scenario ranges, no probability-weighted risks — it is a synthesis, and says so by
   its form.

**The finding that matters most for F2:** one of the articles is explicitly labelled
*"Article conceived and verified by us, generated by AI."* — a major bank ships
AI-written research in production, with human verification and disclosure. That is the
same posture as our `status='draft'` → human `publish` gate. It is a precedent, not a
licence to publish unreviewed.

**Where we can beat them (and where we cannot).** Honest split:

- *Cannot*: proprietary in-house estimates ("BNP Paribas estimates"), named senior
  authors, charts, PDF, audio, a decade of source relationships. Do not pretend parity.
- *Can, and should*: **figure discipline**. Their digests cite no bibliography and no
  links to primary sources — attribution is inline prose only. Our F2 invariant is
  stronger: every number must be traceable to a row we can name, and the post-generation
  numeric check flags anything untraceable. That is a real differentiator, not a
  downgrade.
- *Can*: **cadence and coverage consistency.** Their weekly shape is fixed and
  predictable. Ours is CronJob-driven, so the FR/EN prompts should hard-code the same
  fixed skeleton rather than let the model improvise structure.
- *Should not copy*: their forecasting language. We have no model and no in-house data
  to forecast with. Articles describe *observed* moves from our own quotes, never
  project them.

**Concrete prompt implications (fold into step 4 above):**

1. Fixed skeleton, same every run, per language: `Titre` (Country|Subject style) →
   `Chapeau` (one line, leads with the number) → `Ce qui a bougé` (the figures, with
   the window they cover) → `Contexte` (only headlines we actually hold) →
   `À surveiller` (what would change the picture — phrased as questions, not forecasts)
   → `Limites et sources` (names the input rows; states what the data cannot show) →
   not-investment-advice disclaimer.
2. Every figure inline with its unit and window (`+3,4 % sur une séance`, `en date du
   14/12/2026`). A number without a window is a defect.
3. Digest mode for multi-instrument runs mirrors their geographic nesting; single-topic
   mode mirrors the Charts-of-the-Week single-figure essay.
4. Disclosure line in the article metadata that the text is LLM-generated and
   human-reviewed — same practice as the benchmark, and honest about it.
5. Length: their digests are ~11 min read but *dense*; the thematic note is ~900 words.
   Keep our 600–1200 word target but prefer density over length — no padding.

**Limits of this benchmark (stated, not filled in).** The captures were truncated: the
*Markets Overview* body is delivered as an image and its text was not readable; the
China and nowcast pages were cut off after their first one or two sections; the
forecast-revision tables, if any, were not observed. Publication cadence of the nowcast
product is not stated on the page. So: structure, tagging, disclosure and sourcing
practice are **verified**; full body text of the longer pieces is **not**. Conclusions
above rest only on what was read.

## 7. Deployment artifacts (docker, k8s, crons, azure-pipelines)

All conventions below mirror what exists today (verified in repo 2026-12-15):
multi-stage `sdk:10.0` → `aspnet:10.0` Dockerfiles, GHCR images
`ghcr.io/bbedis/netjournal-<svc>`, namespace `netjournal`, `netjournal-config`
ConfigMap + `netjournal-secrets` Secret, `imagePullSecrets: ghcr-secret`,
Test→Build→Deploy pipeline with secret-key gate and `sed` tag pinning.

### 7.1 Docker

- `docker/Market.Dockerfile` — same pattern as `Collector.Dockerfile` (restore Shared +
  Market csproj, publish, `ENTRYPOINT ["dotnet", "NetJournal.Market.dll"]`). One image
  serves all three run modes (env `Market__RUNMODE`).
- `docker/MarketAdmin.Dockerfile` — Angular admin app, same pattern as `frontend.Dockerfile`
  (node build → nginx, `frontend-entrypoint.sh`/`nginx.conf` reused; admin nginx proxies
  `/api/market/*` to the market service or uses absolute `apiBaseUrl` like netjournal-app).
- `docker/init-db.sql` — append the five `market_*` tables + provider/instrument seed
  rows (§3); **mirror in `k8s/10-postgres.yaml`** (existing convention — volumes don't
  re-run init-db, documented in that file).

### 7.2 Kubernetes (`k8s/`)

- `24-market.yaml` — Deployment `market` (`Market__RUNMODE=api`, replicas 1, same
  envFrom configMap+secrets, resources like `22-collector.yaml`).
- `25-market-cronjobs.yaml` — two CronJobs, same image:
  - `market-collect`: `schedule: "*/20 * * * *"` (**every 20 min** — user decision
    2026-12-15; quota pacing per platform inside each run, §4), `restartPolicy: OnFailure`,
    `concurrencyPolicy: Forbid`, `successfulJobsHistoryLimit: 3`,
    `Market__RUNMODE=collect`.
  - `market-articles`: `schedule: "0 6 * * *"` (daily 06:00 UTC), same guards,
    `Market__RUNMODE=articles` (runs after collect).
- `26-market-admin.yaml` — Deployment + Service for the admin app (image
  `netjournal-market-admin`, name `market-admin`), same pattern as `23-frontend.yaml`.
- ConfigMap `netjournal-config` additions: `MARKET__ARTICLES__MINCHANGEPCT`,
  `MARKET__ARTICLES__LANGUAGES` (`fr,en`), `MARKET__MAXPARALLELFETCHES` (dev 1 via
  appsettings, prod value set per environment — configurable, §4),
  `MARKET__COLLECT__TIMEZONE` if needed.
- Secrets (`netjournal-secrets`, via `scripts/provision-k8s-secrets.sh` + `k8s/SECRETS.md`):
  `EODHD_API_KEY`, `TWELVEDATA_API_KEY`, `ALPHAVANTAGE_API_KEY` — **env var names only**;
  `market_provider.auth_header` stores the name, never the value. Frankfurter needs none.

### 7.3 Azure Pipelines (`azure-pipelines.yml`)

- **Test stage**: `NetJournal.Market.Unit.Tests` + `NetJournal.Market.Integration.Tests`
  run inside the existing `backend-test` job **iff** the test projects are added to
  `NetJournal.sln` and `docker-compose.test.yml` runs `dotnet test` on the solution
  (plan step verifies the compose command; if it enumerates projects, add both).
  Admin app vitest suite: extend the `frontend-test` job or add an `admin-test` job
  (plan-step choice; same Node 22 container pattern).
- **Build stage**: add `build_push market docker/Market.Dockerfile` and
  `build_push market-admin docker/MarketAdmin.Dockerfile` to the `build_push` list
  ("Build & push 6 images"); display name updated.
- **Deploy stage**: extend the required-secret-key loop with `EODHD_API_KEY` (and the
  other provider keys **only if** those providers are seeded enabled — an unused key in
  the gate would block deploys); add `sed -i "s|netjournal-market:latest|netjournal-market:${TAG}|"`
  (+ `netjournal-market-admin`) to the tag-pinning block; `rollout status
  deployment/market` after apply.
- **E2E-Full**: unchanged (news pipeline). *As of 2026-12-20 this is no longer accurate: Market
  is part of the product, so `docker-compose.e2e.full.yml` also runs `market-api`,
  `market-collect` and `market-articles` on the same Postgres, broker and network (plan T8.9).*
- **New E2E-Market job** (user decision 2026-12-15: "docker database + api + admin"):
  *(**Design intent, not built.** As of 2026-12-23: `docker-compose.market.e2e.yml` and
  `scripts/run-e2e-market.sh` are **deleted** — their `verify` curl gate moved into
  `docker-compose.e2e.full.yml` behind `profiles: ["market"]`, so the repo has one e2e file.
  It still has no `market-admin` service and asserts no UI, and no pipeline job exists —
  `azure-pipelines.yml` contains no `market` reference. Invoke the gate with
  `docker compose -f docker-compose.e2e.full.yml --profile market run --rm verify`.)*
  The gate spins Postgres + `market` (api mode) + `market-admin`
  (nginx); **no LLM dependency** (no LlmPreflight gate) and **no live provider calls**
  (provider keys are not available in CI). The job asserts: schema applied (market_*
  tables + seed), management API CRUD (provider/instrument create-read-update-delete,
  quotes endpoint answers), admin UI serves and its vitest suite passes. The collection
  pipeline itself is covered by `NetJournal.Market.Integration.Tests` (Testcontainers
  Postgres + faked `IMarketDataProvider` — fakes in tests are allowed by project rules),
  not by this E2E. Wired as a pipeline job in the Test stage (after Backend/Frontend),
  timeout ~15 min, `down -v` cleanup like E2E-Full.

### 7.4 Scheduling summary

| CronJob | Schedule (UTC) | Mode | Depends on |
|---|---|---|---|
| `market-collect` | **every 20 min** (`*/20 * * * *`) | `collect` | — (quota pacing per platform inside each run) |
| `market-articles` | daily 06:00 | `articles` | previous day's `market-collect` succeeded |

## 8. Non-goals (this spec)

- Intraday/real-time data, WebSocket streaming.
- Paid providers or exceeding free quotas.
- User accounts/login for the admin app (API key only for now).
- Public exposure of market articles in the main search UI (later spec).
- Investment advice of any kind (disclaimer mandatory in F2 output).
- Automated publishing without admin review.

## 9. Decisions log (user, 2026-12-15 — all open questions answered)

1. **Twelve Data licensing**: user has no commercial licence, target is free/personal →
   TD Basic accepted for US equities; constraint recorded in §1.2.3 (drop/pay if the
   project ever monetises).
2. **Seed size**: not capped — "all what you find and all free provider could get";
   bounded only by verified quotas, rotation across days for tight budgets (§3).
3. **Provider mix**: every free provider found, each with its own quota windows and
   cron pacing (§1.2.5, §4). Unverified providers (Finnhub/FMP/Polygon/Stooq/Yahoo) seeded
   `enabled=false` until their limits are verified from their own pages.
4. **Admin auth**: none in dev; `X-API-Key` outside Development (§5). Login = later feature.
5. **Cron**: collect **every 20 min** (`*/20 * * * *`), per-platform request windows
   computed inside each run (§4, §7.4); articles daily 06:00 UTC.
6. **Market E2E gate**: yes — docker compose Postgres + market api + market-admin,
   collect pass + API/admin assertions, no LLM (§7.3).
7. **Name**: admin app = **market-admin** (project `netjournal-market-admin`, image
   `netjournal-market-admin`).
8. **20-min cron semantics + parallelism** (clarified 2026-12-15): each run decides per
   platform whether it is authorised (quota windows); unauthorised platforms get zero
   requests; authorised platforms are fetched in parallel (one task per platform) via
   `Parallel.ForEachAsync` + `SemaphoreSlim` (house pattern, as in `CollectArticlesHandler`);
   concurrency `Market:MaxParallelFetches` configurable — **1 in dev, more in prod** (§4).

## 10. Verification status of this document

- Platform limits in §1: fetched from provider pages on 2026-12-15 (URLs in table).
  Finnhub/FMP/Stooq/Yahoo rows were **explicitly unverified** at that date; §1.3
  (2026-12-16) re-checks them against live calls and supersedes §1 where they disagree.
- §2–§8 were **proposal** when written. As of 2026-12-16 the backend is implemented and
  locally verified (see T8.4 in the plan); the k8s manifests, the pipeline job and the
  Angular admin app are still **not built**. Current-state claims about the existing system
  refer to `SPEC.md` at the repository root (itself static-analysis derived).