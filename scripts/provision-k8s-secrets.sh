#!/usr/bin/env bash
set -euo pipefail
set +x

namespace="${1:-netjournal}"
umask 077
kubectl create namespace "$namespace" --dry-run=client -o yaml | kubectl apply -f - >/dev/null
env_file="$(mktemp)"
trap 'rm -f "$env_file"' EXIT
manifest_path="k8s/02-secrets.local.yaml"

read -r -s -p "Rotated PostgreSQL connection string: " postgres_connection
printf '\n'
read -r -s -p "PostgreSQL container password (must match the connection string): " postgres_password
printf '\n'
read -r -s -p "Rotated RabbitMQ connection string: " rabbitmq_connection
printf '\n'
read -r -s -p "RabbitMQ username: " rabbitmq_user
printf '\n'
read -r -s -p "RabbitMQ password (must match the connection string): " rabbitmq_password
printf '\n'

# LLM is external + per-env. The annotator points LlmClient at any OpenAI-compatible
# server (Ollama, LM Studio, GPT). Endpoint + model are not secret; the API key is.
read -r -p "LLM endpoint (e.g. http://host:11434/v1 or https://api.openai.com/v1): " llm_endpoint
printf '\n'
read -r -p "LLM model (e.g. qwen3:0.6b, gpt-4o-mini): " llm_model
printf '\n'
read -r -s -p "LLM API key (blank for Ollama/LM Studio that ignore it): " llm_api_key
printf '\n'

# Market data providers (NetJournal.Market). market_provider.auth_header stores these ENV
# VAR NAMES and the factory resolves the values from the environment — the values never
# reach the repo or the database. Blank is allowed but NOT harmless: an empty key makes the
# provider answer 401/403 and the fallback chain walk on, so the blanks are reported at the
# end rather than left to surface as missing quotes (SPEC.md gap 23).
#
# Plain POSIX loop, no associative array: the script runs under /usr/bin/env bash, which on
# macOS is bash 3.2 where `declare -A` does not exist.
market_key_names="EODHD_API_KEY TWELVEDATA_API_KEY ALPHAVANTAGE_API_KEY TIINGO_API_KEY MARKETSTACK_API_KEY FMP_API_KEY"
market_key_env=""
market_key_blank=""
for name in $market_key_names; do
  read -r -s -p "$name (market provider, blank to skip): " value
  printf '\n'
  market_key_env="${market_key_env}${name}=${value}
"
  if [ -z "$value" ]; then market_key_blank="$market_key_blank $name"; fi
done

api_key="$(openssl rand -hex 32)"
{
  printf 'CONNECTIONSTRINGS__POSTGRES=%s\n' "$postgres_connection"
  printf 'CONNECTIONSTRINGS__RABBITMQ=%s\n' "$rabbitmq_connection"
  printf 'POSTGRES_PASSWORD=%s\n' "$postgres_password"
  printf 'RABBITMQ_DEFAULT_USER=%s\n' "$rabbitmq_user"
  printf 'RABBITMQ_DEFAULT_PASS=%s\n' "$rabbitmq_password"
  printf 'Authentication__ApiKey=%s\n' "$api_key"
  printf 'API_KEY=%s\n' "$api_key"
  printf 'LLM__ENDPOINT=%s\n' "$llm_endpoint"
  printf 'LLM__MODEL=%s\n' "$llm_model"
  printf 'LLM__APIKEY=%s\n' "$llm_api_key"
  printf '%s' "$market_key_env"
} > "$env_file"

unset postgres_connection postgres_password rabbitmq_connection rabbitmq_user rabbitmq_password api_key llm_endpoint llm_model llm_api_key market_key_env value
kubectl -n "$namespace" create secret generic netjournal-secrets \
  --from-env-file="$env_file" \
  --dry-run=client -o yaml > "$manifest_path"
chmod 600 "$manifest_path"
kubectl apply -f "$manifest_path" >/dev/null
printf 'Secret manifest created at %s and applied in namespace %s. Reapply it with: kubectl apply -f %s\n' \
  "$manifest_path" "$namespace" "$manifest_path"
printf 'Restart affected workloads after completing credential rotation. Keep this YAML out of Git and remove it from shared disks.\n'
if [ -n "$market_key_blank" ]; then
  printf '\nWARNING: no key supplied for:%s\n' "$market_key_blank"
  printf 'Those market providers will be called with an empty key and fail auth. The fallback\n'
  printf 'chain moves to the next source, so collection still runs — with fewer sources than\n'
  printf 'intended. Set the variable and re-run to enable them.\n'
fi
