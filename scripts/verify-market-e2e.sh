#!/bin/sh
# E2E-Market gate — deterministic assertions against the running Market management API.
#
# Proves: the schema (init-db.sql) and the seed (seed-market.sql) landed, and the API reads
# and writes every market_* surface through the house abstractions. Exits 0 on pass, 1 on
# the first failed assertion.
#
# Deliberately NOT asserted here (decision #8): no live provider fetch, no LLM article.
# Runs inside curlimages/curl (alpine), so POSIX sh only — no bash, no jq.

set -u

MARKET_URL="${MARKET_URL:-http://market:8080}"
READY_TIMEOUT="${READY_TIMEOUT:-120}"
READY_POLL="${READY_POLL:-3}"

failures=0

pass() { printf '  ok   %s\n' "$1"; }
fail() { printf '  FAIL %s\n' "$1"; failures=$((failures + 1)); }

# --- wait for the API -------------------------------------------------------------
printf '==> Waiting for %s\n' "$MARKET_URL"
deadline=$(( $(date +%s) + READY_TIMEOUT ))
while :; do
    if curl -sf -o /dev/null "$MARKET_URL/"; then
        pass "API reachable"
        break
    fi
    if [ "$(date +%s)" -ge "$deadline" ]; then
        fail "API never became reachable within ${READY_TIMEOUT}s"
        exit 1
    fi
    sleep "$READY_POLL"
done

# status_only <path> [curl args...] — asserts the HTTP status code.
status_only() {
    path="$1"
    shift
    code=$(curl -s -o /dev/null -w '%{http_code}' "$MARKET_URL$path" "$@")
    printf '%s' "$code"
}

# --- root --------------------------------------------------------------------------
body=$(curl -s "$MARKET_URL/")
case "$body" in
    *"Market API"*) pass "GET / names the service" ;;
    *)              fail "GET / returned unexpected body: $body" ;;
esac

# --- seed landed -------------------------------------------------------------------
body=$(curl -s "$MARKET_URL/api/market/providers")
case "$body" in
    *frankfurter*) pass "seed: frankfurter provider present" ;;
    *)             fail "seed: frankfurter provider missing from GET /api/market/providers" ;;
esac
case "$body" in
    *tiingo*) pass "seed: tiingo provider present" ;;
    *)        fail "seed: tiingo provider missing from GET /api/market/providers" ;;
esac

body=$(curl -s "$MARKET_URL/api/market/instruments")
case "$body" in
    *XAU*) pass "seed: XAU instrument present" ;;
    *)     fail "seed: XAU instrument missing from GET /api/market/instruments" ;;
esac

# --- read surfaces -----------------------------------------------------------------
for path in /api/market/runs /api/market/articles; do
    code=$(status_only "$path")
    if [ "$code" = "200" ]; then
        pass "GET $path -> 200"
    else
        fail "GET $path -> $code (expected 200)"
    fi
done

# --- validation gate (FluentValidation via ValidationFilter) ----------------------
code=$(status_only /api/market/providers \
    -X POST -H 'Content-Type: application/json' \
    --data '{"name":"","baseUrl":"","enabled":true}')
if [ "$code" = "400" ]; then
    pass "POST /api/market/providers with empty name -> 400"
else
    fail "POST /api/market/providers with empty name -> $code (expected 400)"
fi

# --- provider CRUD round trip ------------------------------------------------------
created=$(curl -s -X POST "$MARKET_URL/api/market/providers" \
    -H 'Content-Type: application/json' \
    --data '{"name":"e2e-tmp","baseUrl":"https://example.test","enabled":false}')
id=$(printf '%s' "$created" | sed -n 's/.*"id":"\([^"]*\)".*/\1/p')

if [ -n "$id" ]; then
    pass "POST /api/market/providers -> created (id $id)"

    code=$(status_only "/api/market/providers/$id" \
        -X PUT -H 'Content-Type: application/json' \
        --data "{\"id\":\"$id\",\"name\":\"e2e-tmp\",\"baseUrl\":\"https://example.test\",\"enabled\":false}")
    if [ "$code" = "200" ]; then
        pass "PUT /api/market/providers/{id} -> 200"
    else
        fail "PUT /api/market/providers/{id} -> $code (expected 200)"
    fi

    code=$(status_only "/api/market/providers/$id" -X DELETE)
    if [ "$code" = "204" ]; then
        pass "DELETE /api/market/providers/{id} -> 204"
    else
        fail "DELETE /api/market/providers/{id} -> $code (expected 204)"
    fi

    code=$(status_only "/api/market/providers/$id")
    if [ "$code" = "404" ]; then
        pass "GET deleted provider -> 404"
    else
        fail "GET deleted provider -> $code (expected 404)"
    fi
else
    fail "POST /api/market/providers returned no id; body: $created"
fi

# --- verdict -----------------------------------------------------------------------
if [ "$failures" -eq 0 ]; then
    printf '==> E2E-Market: all assertions passed\n'
    exit 0
fi
printf '==> E2E-Market: %d assertion(s) failed\n' "$failures"
exit 1