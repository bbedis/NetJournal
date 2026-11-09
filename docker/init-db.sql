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
