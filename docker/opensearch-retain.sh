#!/usr/bin/env bash
# Retention bootstrap for the OpenSearch indices this stack writes.
#
# WHY THIS EXISTS: OpenSearch keeps an index forever unless an Index State Management policy is
# attached, and the policy can only be attached at index-creation time — so a template must exist
# BEFORE the first document is written. Nothing in the app creates these indices; OpenSearch
# auto-creates them on first write, and that is the moment the template is consulted.
#
# WHY DATED INDEX NAMES rather than one index with rollover: a non-rollover index's delete phase
# measures min_age from the index's own creation date, so one index per UTC day plus a 30-day
# policy yields exactly "the last 30 days, older gone" with no rollover alias and no data stream
# to manage. The app writes to netjournal-telemetry-<yyyy-MM-dd>; this script only has to make
# sure every future index of that shape inherits the policy.
#
# RE-RUNNABLE, with one honest limit: an index TEMPLATE is a true upsert, but an ISM POLICY is
# not — PUT on an existing policy answers 409 version_conflict. So a re-run creates what is
# missing and LEAVES an existing policy untouched, saying so loudly rather than failing the stack
# up. To change a retention number on a cluster that already has the policy, delete it first:
#   curl -X DELETE "$URL/_plugins/_ism/policies/<id>" && ./docker/opensearch-retain.sh
set -euo pipefail

URL="${OPENSEARCH_URL:-http://localhost:9200}"

put() { # $1 = label, $2 = method+path, $3 = json body
  local code
  code=$(curl -s -o /tmp/retain-out.json -w '%{http_code}' -X PUT \
    -H 'Content-Type: application/json' \
    -d "$3" "$URL$2")
  case "$code" in
    200|201) echo "opensearch-retain: ok $1 (HTTP $code)" ;;
    409)     echo "opensearch-retain: WARN $1 already exists — left AS-IS (delete it first to change it)" >&2 ;;
    *)       echo "opensearch-retain: FAILED $1 (HTTP $code) at $URL$2" >&2
             cat /tmp/retain-out.json >&2 || true
             exit 1 ;;
  esac
}

# ── Policies ──────────────────────────────────────────────────────────────────────────────────
# 30 days of timings, 7 days of logs — the user's numbers, and both far below what an unbounded
# index would grow to on the small infrastructure this runs on.
#
# The age condition is min_index_age on the TRANSITION, not a policy-level floor: a policy with
# only a "delete" state and no transition into it is unreachable, and the index would sit in the
# first state forever. That is the whole retention mechanism, so it is worth stating plainly.

put "policy netjournal-telemetry-retention (30d)" /_plugins/_ism/policies/netjournal-telemetry-retention '{
  "policy": {
    "description": "Keep 30 days of pipeline timing, then delete the daily index.",
    "default_state": "retention",
    "states": [
      {
        "name": "retention",
        "actions": [],
        "transitions": [
          { "state_name": "delete", "conditions": { "min_index_age": "30d" } }
        ]
      },
      { "name": "delete", "actions": [ { "delete": {} } ], "transitions": [] }
    ],
    "ism_template": [ { "index_patterns": ["netjournal-telemetry-*"], "priority": 100 } ]
  }
}'

put "policy netjournal-logs-retention (7d)" /_plugins/_ism/policies/netjournal-logs-retention '{
  "policy": {
    "description": "Keep 7 days of application logs, then delete the daily index.",
    "default_state": "retention",
    "states": [
      {
        "name": "retention",
        "actions": [],
        "transitions": [
          { "state_name": "delete", "conditions": { "min_index_age": "7d" } }
        ]
      },
      { "name": "delete", "actions": [ { "delete": {} } ], "transitions": [] }
    ],
    "ism_template": [ { "index_patterns": ["netjournal-logs-*"], "priority": 100 } ]
  }
}'

# ── Index templates ───────────────────────────────────────────────────────────────────────────
# These are what attach the policy. The template is also what a newly created index actually reads.
#
# The TELEMETRY template carries explicit mappings, not just settings: left to dynamic mapping every
# string lands as `text`, and a text field cannot be aggregated — "average duration by source" would
# fail with "Text fields are not optimised for ... aggregations". Declaring them keyword is what
# makes the dashboard's aggregations possible at all.
#
# number_of_replicas: 0 — the dev cluster is a single node, so a replica can never be assigned
# and every index it creates leaves the cluster yellow. The articles index already does; these two
# do not add to it.

put "template netjournal-telemetry (30d)" /_index_template/netjournal-telemetry '{
  "index_patterns": ["netjournal-telemetry-*"],
  "priority": 100,
  "template": {
    "settings": {
      "number_of_shards": 1,
      "number_of_replicas": 0,
      "plugins.index_state_management.policy_id": "netjournal-telemetry-retention"
    },
    "mappings": {
      "properties": {
        "kind":       { "type": "keyword" },
        "name":       { "type": "keyword" },
        "provider":   { "type": "keyword" },
        "sourceType": { "type": "keyword" },
        "error":      { "type": "keyword" },
        "durationMs": { "type": "long" },
        "success":    { "type": "boolean" },
        "atUtc":      { "type": "date" }
      }
    }
  }
}'

put "template netjournal-logs (7d)" /_index_template/netjournal-logs '{
  "index_patterns": ["netjournal-logs-*"],
  "priority": 100,
  "template": {
    "settings": {
      "number_of_shards": 1,
      "number_of_replicas": 0,
      "plugins.index_state_management.policy_id": "netjournal-logs-retention"
    }
  }
}'

# ── Attach the policy to indices that already exist ──────────────────────────────────────────
# A template only governs indices created AFTER it, so an index the app auto-created before this
# script ever ran would keep its "no policy" setting forever and never expire. Attaching here is
# what makes the ordering irrelevant: whoever writes first, the next run of this script converges.
attach_existing() { # $1 = index pattern, $2 = policy id
  local indices
  indices=$(curl -s "$URL/_cat/indices/$1?h=index" | tr -d ' ')
  [[ -z "$indices" ]] && { echo "opensearch-retain: no existing $1 indices to attach"; return 0; }
  local idx code
  for idx in $indices; do
    code=$(curl -s -o /tmp/retain-attach.json -w '%{http_code}' -X POST \
      -H 'Content-Type: application/json' "$URL/_plugins/_ism/add/$idx" -d "{\"policy_id\":\"$2\"}")
    # 409 = already managed by some policy; that is not an error, just nothing to do.
    if [[ "$code" == "200" ]]; then
      echo "opensearch-retain: attached $2 to existing $idx"
    elif [[ "$code" != "409" ]]; then
      echo "opensearch-retain: WARN could not attach $2 to $idx (HTTP $code)" >&2
    fi
  done
}

attach_existing 'netjournal-telemetry-*' 'netjournal-telemetry-retention'
attach_existing 'netjournal-logs-*'      'netjournal-logs-retention'

echo "opensearch-retain: done against $URL"