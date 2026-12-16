#!/usr/bin/env bash
# Run the MARKET end-to-end verification (deterministic: no live provider, no LLM).
#
# Brings up postgres (init-db.sql + seed-market.sql) + the Market API + a `verify` service
# that asserts the seeded schema and the full management CRUD surface, then exits 0.
# Any failed assertion fails the gate.
#
# Override the readiness budget via env, e.g.:
#   READY_TIMEOUT=300 ./scripts/run-e2e-market.sh
#
# Usage:
#   ./scripts/run-e2e-market.sh
set -euo pipefail

cd "$(dirname "$0")/.."

COMPOSE_FILE="docker-compose.market.e2e.yml"

echo "==> Building + running Market e2e verification (no live provider, no LLM)"
docker compose -f "$COMPOSE_FILE" up --build --abort-on-container-exit \
  --exit-code-from verify

rc=$?
echo "==> Cleaning up"
docker compose -f "$COMPOSE_FILE" down -v || true
exit $rc