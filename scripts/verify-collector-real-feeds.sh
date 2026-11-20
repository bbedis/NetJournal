#!/usr/bin/env bash
# Verify the COLLECTOR alone fetched + persisted >=1 article for each of the 8 REAL
# economy/finance feeds — the "collector gets articles from real sources" check,
# decoupled from the full LLM pipeline (no annotator, no OpenSearch, no frontend, no LLM).
#
# Live-strict (matches collector-real-feeds.spec.ts): a dead/blocked feed FAILS this gate
# rather than hollow-passing. The 8 names below MUST stay in sync with
# REAL_FEED_SOURCES in tests/e2e/collector-real-feeds.spec.ts and with Collector__Sources__1..8
# in docker-compose.collector.real.yml.
#
# Runs inside the `verify` service of docker-compose.collector.real.yml on the postgres:17
# image (ships psql + bash). Polls `articles.source_name` until all 8 are present, then exits 0.
set -uo pipefail

# Ensure psql is on PATH. The postgres image bakes it onto PATH via ENV, but the `verify`
# service overrides the image entrypoint with `bash`, so resolve the bin dir explicitly and
# be robust to an image that does not export it.
for _d in /usr/lib/postgresql/*/bin; do PATH="$_d:$PATH"; break; done

# psql connection (defaults match docker-compose.collector.real.yml).
PGHOST="${PGHOST:-postgres}"
PGPORT="${PGPORT:-5432}"
PGUSER="${PGUSER:-netjournal}"
PGPASSWORD="${PGPASSWORD:-netjournal}"
PGDATABASE="${PGDATABASE:-netjournal}"

# The 8 real feeds (sources 1..8). Source 0 "Google News Business" is asserted by the
# full-flow gate, not here.
EXPECTED=(
  "Le Monde Économie"
  "BFM Business Économie"
  "France Info Économie"
  "France Info À la une"
  "CNBC Finance"
  "Yahoo Finance (AAPL)"
  "FT Home"
  "Investing.com FR"
)

POLL_SECONDS="${POLL_SECONDS:-5}"
# 1800s budget: the verify compose sets PollingIntervalMinutes=2, so ~15 cycles fit.
TIMEOUT_SECONDS="${TIMEOUT_SECONDS:-1800}"

# Build ARRAY['a','b',...] from the expected names (none contain a single quote).
EXPECTED_SQL="$(printf "ARRAY['%s']" "${EXPECTED[@]}")"

query() {
  PGPASSWORD="$PGPASSWORD" psql -h "$PGHOST" -p "$PGPORT" -U "$PGUSER" -d "$PGDATABASE" \
    -tAq -c "$1"
}

echo "==> verify: waiting up to ${TIMEOUT_SECONDS}s for the collector to persist >=1 row for each of ${#EXPECTED[@]} real feeds (poll ${POLL_SECONDS}s)..."

deadline=$(( $(date +%s) + TIMEOUT_SECONDS ))
attempt=0
while [ "$(date +%s)" -lt "$deadline" ]; do
  attempt=$(( attempt + 1 ))
  # Expected set MINUS the distinct source_names present in `articles` = still-missing feeds.
  missing="$(query "
    SELECT UNNEST(${EXPECTED_SQL}) AS name
    EXCEPT
    SELECT DISTINCT source_name FROM articles WHERE source_name IS NOT NULL;
  ")"

  if [ -z "$missing" ]; then
    echo "==> verify: PASS — all ${#EXPECTED[@]} real feeds persisted by the collector (attempt ${attempt})."
    query "SELECT source_name || '  (' || count(*) || ' rows)' AS source FROM articles GROUP BY source_name ORDER BY source_name;"
    exit 0
  fi

  echo "==> verify: (attempt ${attempt}) still missing: $(printf '%s' "$missing" | paste -sd ', ' -)"
  sleep "$POLL_SECONDS"
done

echo "==> verify: FAIL — timeout after ${TIMEOUT_SECONDS}s. A dead/blocked feed fails this gate (live-strict)."
echo "==> verify: feeds that DID persist:"
query "SELECT DISTINCT source_name FROM articles WHERE source_name IS NOT NULL ORDER BY 1;" || true
exit 1
