#!/bin/sh
# seed-test-data.sh — Waits for OpenSearch then seeds test articles
# Used by the e2e-seed container in docker-compose.e2e.yml
set -eu

OS_URL="${OPENSEARCH_URL:-http://opensearch:9200}"
PG_HOST="${POSTGRES_HOST:-postgres}"
PG_DB="${POSTGRES_DB:-netjournal}"
PG_USER="${POSTGRES_USER:-netjournal}"
PG_PASS="${POSTGRES_PASSWORD:-netjournal}"
INDEX="${OPENSEARCH_INDEX:-netjournal-articles}"

echo "⏳ Waiting for OpenSearch at $OS_URL ..."
until wget -q -O /dev/null "$OS_URL/_cluster/health?wait_for_status=yellow&timeout=2s" 2>/dev/null; do
  sleep 2
done
echo "✅ OpenSearch is up"

echo "⏳ Waiting for Postgres at $PG_HOST ..."
until PGPASSWORD="$PG_PASS" psql -h "$PG_HOST" -U "$PG_USER" -d "$PG_DB" -c "SELECT 1" >/dev/null 2>&1; do
  sleep 2
done
echo "✅ Postgres is up"

# ── Create OpenSearch index with mapping ──
echo "📦 Creating OpenSearch index '$INDEX' ..."
wget -q -O /dev/null --method=PUT --header="Content-Type: application/json" \
  --body-data='{
  "settings": { "number_of_shards": 1, "number_of_replicas": 0 },
  "mappings": {
    "properties": {
      "id":          { "type": "keyword" },
      "title":       { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
      "content":     { "type": "text" },
      "url":         { "type": "keyword" },
      "sourceName":  { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
      "sourceType":  { "type": "keyword" },
      "publishedAt": { "type": "date" },
      "collectedAt": { "type": "date" },
      "status":      { "type": "keyword" },
      "metadata": {
        "properties": {
          "companies": { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
          "persons":   { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
          "countries": { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
          "cities":    { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
          "events":    { "type": "text", "fields": { "keyword": { "type": "keyword" } } },
          "tags":      { "type": "text", "fields": { "keyword": { "type": "keyword" } } }
        }
      },
      "createdAt":   { "type": "date" },
      "updatedAt":   { "type": "date" }
    }
  }
}' "$OS_URL/$INDEX" 2>/dev/null || echo "(index may already exist)"

# ── Seed articles into OpenSearch ──
echo "📝 Seeding test articles into OpenSearch ..."

ARTICLE1_ID="a0000000-0000-0000-0000-000000000001"
ARTICLE2_ID="a0000000-0000-0000-0000-000000000002"
ARTICLE3_ID="a0000000-0000-0000-0000-000000000003"

seed_article() {
  local id="$1"
  local body="$2"
  wget -q -O /dev/null --method=PUT --header="Content-Type: application/json" \
    --body-data="$body" "$OS_URL/$INDEX/_doc/$id"
}

seed_article "$ARTICLE1_ID" '{
  "id": "'"$ARTICLE1_ID"'",
  "title": "Angular 21 Released with Signals and Zone-Less Support",
  "content": "Google has released Angular 21, the latest major version of the popular web framework. Key features include stable Signals API, full zone-less change detection, and improved server-side rendering.",
  "url": "https://blog.angular.dev/angular-21",
  "sourceName": "Angular Blog",
  "sourceType": "rss",
  "publishedAt": "2026-10-15T10:00:00Z",
  "collectedAt": "2026-10-15T11:00:00Z",
  "status": "indexed",
  "metadata": {
    "companies": ["Google"],
    "persons": ["Minko Gechev"],
    "countries": ["United States"],
    "cities": ["Mountain View"],
    "events": ["Angular Release"],
    "tags": ["angular", "web", "frontend", "signals"]
  },
  "createdAt": "2026-10-15T11:00:00Z",
  "updatedAt": "2026-10-15T11:00:00Z"
}'

seed_article "$ARTICLE2_ID" '{
  "id": "'"$ARTICLE2_ID"'",
  "title": "OpenSearch 3.0 Delivers Blazing-Fast Vector Search",
  "content": "Amazon has announced OpenSearch 3.0 with native vector search capabilities, delivering 2x faster k-NN queries and seamless integration with LLM pipelines for RAG applications.",
  "url": "https://opensearch.org/blog/opensearch-3",
  "sourceName": "OpenSearch Blog",
  "sourceType": "rss",
  "publishedAt": "2026-10-20T08:00:00Z",
  "collectedAt": "2026-10-20T09:00:00Z",
  "status": "indexed",
  "metadata": {
    "companies": ["Amazon"],
    "persons": [],
    "countries": ["United States"],
    "cities": ["Seattle"],
    "events": [],
    "tags": ["opensearch", "database", "vector-search", "ai"]
  },
  "createdAt": "2026-10-20T09:00:00Z",
  "updatedAt": "2026-10-20T09:00:00Z"
}'

seed_article "$ARTICLE3_ID" '{
  "id": "'"$ARTICLE3_ID"'",
  "title": ".NET 10 LTS Brings Native AOT to ASP.NET Core",
  "content": "Microsoft has released .NET 10 as a Long-Term Support version. The headline feature is full Native AOT support for ASP.NET Core minimal APIs, reducing startup time to under 50ms and memory usage by 60%.",
  "url": "https://devblogs.microsoft.com/dotnet/dotnet-10",
  "sourceName": "Microsoft DevBlog",
  "sourceType": "rss",
  "publishedAt": "2026-11-01T14:00:00Z",
  "collectedAt": "2026-11-01T15:00:00Z",
  "status": "indexed",
  "metadata": {
    "companies": ["Microsoft"],
    "persons": ["Scott Hunter"],
    "countries": ["United States"],
    "cities": ["Redmond"],
    "events": [".NET Conf 2026"],
    "tags": ["dotnet", "aspnet", "aot", "performance"]
  },
  "createdAt": "2026-11-01T15:00:00Z",
  "updatedAt": "2026-11-01T15:00:00Z"
}'

# ── Seed same articles into Postgres ──
echo "📝 Seeding test articles into Postgres ..."

PGPASSWORD="$PG_PASS" psql -h "$PG_HOST" -U "$PG_USER" -d "$PG_DB" <<'SQL'
INSERT INTO articles (id, title, content, url, source_name, source_type, published_at, collected_at, status, metadata, created_at, updated_at, url_hash)
VALUES
  ('a0000000-0000-0000-0000-000000000001',
   'Angular 21 Released with Signals and Zone-Less Support',
   'Google has released Angular 21, the latest major version of the popular web framework. Key features include stable Signals API, full zone-less change detection, and improved server-side rendering.',
   'https://blog.angular.dev/angular-21', 'Angular Blog', 'rss',
   '2026-10-15 10:00:00', '2026-10-15 11:00:00', 'indexed',
   '{"companies":["Google"],"persons":["Minko Gechev"],"countries":["United States"],"cities":["Mountain View"],"events":["Angular Release"],"tags":["angular","web","frontend","signals"]}',
   '2026-10-15 11:00:00', '2026-10-15 11:00:00',
   md5('https://blog.angular.dev/angular-21')),

  ('a0000000-0000-0000-0000-000000000002',
   'OpenSearch 3.0 Delivers Blazing-Fast Vector Search',
   'Amazon has announced OpenSearch 3.0 with native vector search capabilities, delivering 2x faster k-NN queries and seamless integration with LLM pipelines for RAG applications.',
   'https://opensearch.org/blog/opensearch-3', 'OpenSearch Blog', 'rss',
   '2026-10-20 08:00:00', '2026-10-20 09:00:00', 'indexed',
   '{"companies":["Amazon"],"persons":[],"countries":["United States"],"cities":["Seattle"],"events":[],"tags":["opensearch","database","vector-search","ai"]}',
   '2026-10-20 09:00:00', '2026-10-20 09:00:00',
   md5('https://opensearch.org/blog/opensearch-3')),

  ('a0000000-0000-0000-0000-000000000003',
   '.NET 10 LTS Brings Native AOT to ASP.NET Core',
   'Microsoft has released .NET 10 as a Long-Term Support version. The headline feature is full Native AOT support for ASP.NET Core minimal APIs, reducing startup time to under 50ms and memory usage by 60%.',
   'https://devblogs.microsoft.com/dotnet/dotnet-10', 'Microsoft DevBlog', 'rss',
   '2026-11-01 14:00:00', '2026-11-01 15:00:00', 'indexed',
   '{"companies":["Microsoft"],"persons":["Scott Hunter"],"countries":["United States"],"cities":["Redmond"],"events":[".NET Conf 2026"],"tags":["dotnet","aspnet","aot","performance"]}',
   '2026-11-01 15:00:00', '2026-11-01 15:00:00',
   md5('https://devblogs.microsoft.com/dotnet/dotnet-10'))
ON CONFLICT (id) DO NOTHING;
SQL

# ── Force OpenSearch refresh ──
wget -q -O /dev/null --method=POST "$OS_URL/$INDEX/_refresh"

echo "✅ Seeded 3 test articles into OpenSearch + Postgres"
echo "🎯 Ready for E2E tests!"

