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
    url_hash TEXT UNIQUE
);

CREATE INDEX IF NOT EXISTS idx_status ON articles(status);
CREATE INDEX IF NOT EXISTS idx_published ON articles(published_at DESC);
CREATE INDEX IF NOT EXISTS idx_metadata_gin ON articles USING GIN (metadata);
CREATE INDEX IF NOT EXISTS idx_url_hash ON articles USING btree (url_hash);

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
