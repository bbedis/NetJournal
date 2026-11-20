#!/usr/bin/env bash
# Run the COLLECTOR-ONLY real-sources verification (real RSS, no LLM, no full pipeline).
#
# Brings up postgres + rabbitmq + the collector + a `verify` service that polls `articles`
# until each of the 8 real economy/finance feeds has persisted >=1 row, then exits 0. A dead
# or blocked feed fails the gate (live-strict). No host LM Studio is required; the only
# precondition is internet egress from the collector container to reach the real feeds.
#
# Override the gate budget via env, e.g.:
#   TIMEOUT_SECONDS=3600 ./scripts/run-e2e-collector.sh
#
# Usage:
#   ./scripts/run-e2e-collector.sh
set -euo pipefail

cd "$(dirname "$0")/.."

COMPOSE_FILE="docker-compose.collector.real.yml"

echo "==> Building + running collector-only real-sources verification (no LLM)"
docker compose -f "$COMPOSE_FILE" up --build --abort-on-container-exit \
  --exit-code-from verify

rc=$?
echo "==> Cleaning up (volumes removed so the next run starts fresh)"
docker compose -f "$COMPOSE_FILE" down -v || true
exit $rc
