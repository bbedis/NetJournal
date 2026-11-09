#!/usr/bin/env bash
# Run the FULL production-simulation e2e (real pipeline + real LLM, no seed).
#
# Precondition: an OpenAI-compatible LLM is running on the host (LM Studio default)
# with the model loaded. Override via env:
#   LLM_ENDPOINT (default http://host.docker.internal:1234/v1, used by the runner)
#   LLM_MODEL    (default gpt-oss-20b)
#   LLM_API_KEY  (default none)
#
# Usage:
#   LLM_MODEL=gpt-oss-20b ./scripts/run-e2e-full.sh
set -euo pipefail

cd "$(dirname "$0")/.."

LLM_MODEL="${LLM_MODEL:-gpt-oss-20b}"
LLM_API_KEY="${LLM_API_KEY:-none}"

echo "==> Building + running full production-simulation e2e (model=$LLM_MODEL)"
docker compose -f docker-compose.e2e.full.yml up --build --abort-on-container-exit \
  --exit-code-from e2e-tests

rc=$?
echo "==> Cleaning up (volumes removed so the next run starts fresh)"
docker compose -f docker-compose.e2e.full.yml down -v || true
exit $rc
