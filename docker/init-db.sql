CREATE TABLE IF NOT EXISTS articles (
    id UUID PRIMARY KEY,
    title TEXT NOT NULL,
    content TEXT,
    url TEXT UNIQUE NOT NULL,
    source_name TEXT,
    source_type TEXT,
    published_at TIMESTAMP,
    collected_at TIMESTAMP DEFAULT NOW(),
    status TEXT DEFAULT 'pending_annotation',
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMP DEFAULT NOW(),
    updated_at TIMESTAMP,
    url_hash TEXT UNIQUE,
    batch_id UUID
);

CREATE INDEX IF NOT EXISTS idx_status ON articles(status);
CREATE INDEX IF NOT EXISTS idx_published ON articles(published_at DESC);
CREATE INDEX IF NOT EXISTS idx_metadata_gin ON articles USING GIN (metadata);
CREATE INDEX IF NOT EXISTS idx_url_hash ON articles USING btree (url_hash);
-- One collector cycle = one batch; the completion check counts remaining vs total per batch.
CREATE INDEX IF NOT EXISTS idx_articles_batch ON articles(batch_id, status);

-- Per-source mutable collection state (collector): last HTTP validators seen (conditional
-- GET) + 429 cooldown (next_attempt_at; NULL = eligible now). Shared across replicas.
-- NOTE (dev): a persistent pgdata volume does NOT re-run init-db.sql — recreate the volume
-- (docker compose down -v && up) to materialize this table.
CREATE TABLE IF NOT EXISTS source_cache (
    source_url      TEXT        PRIMARY KEY,
    etag            TEXT,
    last_modified   TIMESTAMPTZ,
    next_attempt_at TIMESTAMPTZ,
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- Market intelligence (NetJournal.Market): provider registry, curated instrument universe,
-- daily EOD quotes, run bookkeeping, and admin-reviewed LLM articles.
--
-- Quota accounting: market_provider_usage counts HTTP ATTEMPTS, not quotes written. The
-- earlier design derived usage from market_quote.collected_at, which silently under-counted
-- every 404 and 429 — a call that returns nothing still costs the provider its allowance
-- (EODHD's own docs state 404s are billed). A run that failed every instrument therefore
-- looked like a free day.
CREATE TABLE IF NOT EXISTS market_provider (
    id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name           TEXT UNIQUE NOT NULL,
    base_url       TEXT NOT NULL,
    auth_header    TEXT,
    rate_per_min   INT,
    rate_per_day   INT,
    rate_per_month INT,
    enabled        BOOLEAN NOT NULL DEFAULT TRUE,
    created_at     TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at     TIMESTAMPTZ NOT NULL DEFAULT now()
);

-- One row per provider per GMT day: how many HTTP attempts that provider has cost us.
-- Incremented before every request, so a 404/429/quota-rejected call is never invisible.
CREATE TABLE IF NOT EXISTS market_provider_usage (
    provider_id UUID NOT NULL REFERENCES market_provider(id),
    usage_date  DATE NOT NULL,
    calls       INT  NOT NULL DEFAULT 0,
    PRIMARY KEY (provider_id, usage_date)
);

-- The provider registry and the counter above are SHARED with the Collector, not duplicated:
-- the quota belongs to the API key, and one key can serve both services, so two registries would
-- each hold half the truth and neither could close a gate the other had already spent.
--
-- cadence_minutes: how often a source on this key is worth fetching, independent of the global
-- poll interval. NULL = unscheduled (polled every cycle). It is a FRESHNESS knob, not a quota —
-- rate_per_day is the quota, and market_provider_usage is what enforces it.
--
-- There is deliberately NO key_env column: auth_header above already stores the ENV VAR NAME and
-- never a key value. Forking that into a second column would fork the rule that keeps credentials
-- out of the database.
ALTER TABLE market_provider ADD COLUMN IF NOT EXISTS cadence_minutes INT;

-- The Collector's source list, moving out of Collector:Sources configuration so that one list
-- exists instead of a running config and a k8s manifest that drift apart. provider_id points at
-- the SHARED registry above; url stays the source_cache key, so it stays unique and keyless.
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

CREATE TABLE IF NOT EXISTS market_instrument (
    id               UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    symbol           TEXT NOT NULL,
    name             TEXT NOT NULL,
    kind             TEXT NOT NULL,
    continent        TEXT,
    country          TEXT,
    currency         TEXT,
    provider_id      UUID NOT NULL REFERENCES market_provider(id),
    fetch_frequency  TEXT NOT NULL DEFAULT 'daily',
    enabled          BOOLEAN NOT NULL DEFAULT TRUE,
    last_fetched_at  TIMESTAMPTZ,
    next_attempt_at  TIMESTAMPTZ,
    -- Exchange session (IANA zone + local close time): the collect gate will not fetch while
    -- the session is open, so an intraday print can never be stored as the day's close.
    -- NULL = ungated (legacy +24h cadence). Seed-managed.
    market_tz        TEXT,
    market_close     TIME,
    created_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at       TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (provider_id, symbol)
);

CREATE INDEX IF NOT EXISTS idx_market_instrument_kind_country ON market_instrument(kind, country);

-- Ordered fetch plan per instrument: try provider at position 0, then 1, 2 ... on failure.
-- provider_symbol is stored per row because the same instrument is not spelled the same way
-- everywhere — EODHD wants GSPC.INDX where Yahoo and FMP want ^GSPC. An instrument with no
-- rows here is fetched from its single market_instrument.provider_id (backward compatible).
CREATE TABLE IF NOT EXISTS market_instrument_source (
    id              UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    instrument_id   UUID NOT NULL REFERENCES market_instrument(id),
    provider_id     UUID NOT NULL REFERENCES market_provider(id),
    provider_symbol TEXT NOT NULL,
    position        INT  NOT NULL,
    UNIQUE (instrument_id, position),
    UNIQUE (instrument_id, provider_id)
);

CREATE TABLE IF NOT EXISTS market_quote (
    id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    instrument_id  UUID NOT NULL REFERENCES market_instrument(id),
    quote_date     DATE NOT NULL,
    open           NUMERIC,
    high           NUMERIC,
    low            NUMERIC,
    close          NUMERIC NOT NULL,
    volume         BIGINT,
    currency       TEXT,
    provider       TEXT NOT NULL,
    collected_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (instrument_id, quote_date)
);

CREATE INDEX IF NOT EXISTS idx_market_quote_instrument_date ON market_quote(instrument_id, quote_date);

CREATE TABLE IF NOT EXISTS market_collection_run (
    id                 UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    run_mode           TEXT NOT NULL,
    started_at         TIMESTAMPTZ NOT NULL,
    finished_at        TIMESTAMPTZ,
    status             TEXT NOT NULL,
    instruments_total  INT NOT NULL DEFAULT 0,
    quotes_written     INT NOT NULL DEFAULT 0,
    errors             JSONB NOT NULL DEFAULT '[]'
);

CREATE TABLE IF NOT EXISTS market_article (
    id             UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    topic_key      TEXT NOT NULL,
    language       TEXT NOT NULL,
    title          TEXT NOT NULL,
    body           TEXT NOT NULL,
    status         TEXT NOT NULL DEFAULT 'draft',
    model          TEXT NOT NULL,
    instruments    JSONB NOT NULL,
    news_refs      JSONB NOT NULL,
    generated_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    published_at   TIMESTAMPTZ,
    UNIQUE (topic_key, language)
);

-- Async regeneration: the row carries its own in-flight marker so the console can show a
-- spinner that survives a reload. NULL = idle. The ALTER is here because CREATE TABLE IF NOT
-- EXISTS never touches a database that already has the table.
ALTER TABLE market_article ADD COLUMN IF NOT EXISTS regenerating_at TIMESTAMPTZ;
