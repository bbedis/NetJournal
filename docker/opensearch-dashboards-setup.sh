#!/usr/bin/env bash
# Installs the pipeline-telemetry dashboard into OpenSearch Dashboards.
#
# WHY THIS EXISTS: nothing in the app creates Dashboards saved objects, so a fresh volume gives you
# an empty Dashboards and no way to see what the pipeline is doing. This script is the dashboard's
# source of truth — re-running it converges, and a wiped volume gets the same dashboard back.
#
# WHY SAVED OBJECTS AND NOT THE LENS API: this Dashboards distribution ships no Lens plugin
# (`/api/saved_objects/lens` answers "Unsupported saved object type: 'lens'"), so the panels are the
# legacy `visualization` type. Four things about that type are not guessable from the docs; all were
# read off objects written to the live 2.17.0 cluster on 2026-12-26:
#   - the index pattern is bound by a REFERENCE named
#     "kibanaSavedObjectMeta.searchSourceJSON.index", not by anything inside visState — without it a
#     panel fails to load with "Trying to initialize aggs without index pattern";
#   - a per-panel query filter lives in attributes.kibanaSavedObjectMeta.searchSourceJSON.query,
#     which is what lets one panel show only failures and another only sources;
#   - PUT is update-only (a missing id answers 404), so a chosen id can only be minted through
#     POST /api/saved_objects/_bulk_create, which takes a bare ARRAY and reports a per-object 409
#     inside an HTTP 200 when the id already exists;
#   - a bucket's schema names the AXIS it feeds, and it differs per chart type: "bucket" for a data
#     table, "segment" for an XY chart's x-axis. The chart's own visState type is a short name too —
#     Area is "area", and Vertical Bar is "histogram" (not "vertical_bar", which is only the URL's
#     create-type id and is rejected).
#
# Hence the two passes below: bulk-create mints whatever ids are missing, then PUT converges the
# content. The PUT pass is the authoritative one — it is what fails loudly if a payload is wrong.
set -euo pipefail

OSD="${OPENSEARCH_DASHBOARDS_URL:-http://localhost:5601}"
PATTERN_ID='netjournal-telemetry'
PATTERN_TITLE='netjournal-telemetry-*'
TIME_FIELD='atUtc'

# Dashboards opens its saved-object migrations some seconds after the container starts, and this
# one-shot service starts as soon as OPENSEARCH is healthy — not as soon as Dashboards is. Poll
# rather than assume, or the first `up` on a fresh cluster fails and the dashboard is silently gone.
code=000
for _ in $(seq 1 60); do
  code=$(curl -s -o /dev/null -w '%{http_code}' "$OSD/api/status" || true)
  [[ "$code" == "200" ]] && break
  sleep 2
done
if [[ "$code" != "200" ]]; then
  echo "opensearch-dashboards-setup: Dashboards never became ready at $OSD (last HTTP $code)" >&2
  exit 1
fi

# ── Render the saved objects ───────────────────────────────────────────────────────────────────
# python3 renders the payloads because a visState is JSON nested inside JSON, and hand-escaping that
# in bash is how you get a panel that saves fine and then refuses to open. It writes each object to
# its own file, prints one "type<TAB>id<TAB>path<TAB>converge" line per object for the loop below,
# and writes the bulk-create array.
#
# The index pattern is marked converge=no: it is created if absent but never overwritten, so that
# anything done to it by hand survives a re-run.
mkdir -p /tmp/osd
manifest=$(python3 - "$PATTERN_ID" "$PATTERN_TITLE" "$TIME_FIELD" <<'PY'
import json, sys

pattern_id, pattern_title, time_field = sys.argv[1:4]
out = "/tmp/osd"
lines, bulk = [], []

# (title, per-panel DQL filter, dimension field, bucket size)
TABLES = [
    ("Duration by stage",   None,                           "kind",     5),
    ("Commands & queries",  "kind: command or kind: query", "name",     30),
    ("Sources by provider", "kind: source",                 "provider", 30),
    ("Failures",            "success: false",               "name",     30),
]
TABLE_METRICS = [("count", None), ("avg", "durationMs"), ("max", "durationMs")]

# (title, chart type, per-panel DQL filter, x-axis bucket)
#
# Sources and commands are charted separately on purpose: a source fetch is ~100ms and an annotation
# is ~20,000ms, so one shared y-axis would flatten the sources into a flat line at zero.
CHARTS = [
    ("Duration over time — collection & annotation", "area",      "kind: command", ("date_histogram", "atUtc")),
    ("Duration over time — source fetching",         "area",      "kind: source",  ("date_histogram", "atUtc")),
    ("Average duration by provider",                 "histogram", "kind: source",  ("terms", "provider")),
]
CHART_METRIC = ("avg", "durationMs")

# (x, y, w, h) on the 48-column dashboard grid: 4 tables, then 2 half-width charts, then a full-width one.
GRID = [(0, 0, 24, 16), (24, 0, 24, 16), (0, 16, 24, 16), (24, 16, 24, 16),
        (0, 32, 24, 16), (24, 32, 24, 16), (0, 48, 48, 16)]

def slug(title):
    return "nj-" + title.lower().replace(" ", "-").replace("&", "and").replace("—", "")

def terms(field, size, schema):
    return {"id": None, "enabled": True, "type": "terms", "schema": schema,
            "params": {"field": field, "missingBucket": False, "missingBucketLabel": "Missing",
                       "order": "desc", "orderBy": "1", "otherBucket": False,
                       "otherBucketLabel": "Other", "size": size}}

def date_histogram(field):
    return {"id": None, "enabled": True, "type": "date_histogram", "schema": "segment",
            "params": {"drop_partials": False, "extended_bounds": {}, "field": field,
                       "interval": "auto", "min_doc_count": 1, "scaleMetricValues": False,
                       "timeRange": {"from": "now-24h", "to": "now"},
                       "useNormalizedOpenSearchInterval": True}}

def metric(kind, field):
    return {"id": None, "enabled": True, "type": kind, "schema": "metric",
            "params": {} if field is None else {"field": field}}

def table_vis(title, query, field, size):
    # Metrics take ids 1..N and the bucket comes after: the bucket's orderBy:"1" names a METRIC id.
    # (A version of this script pointed it at the bucket's own id and the panel died with "Maximum
    # call stack size exceeded" inside the data plugin. That is what was observed, not an isolated
    # cause — a second defect was live at the same time — so treat "orderBy must name a metric" as
    # the rule.)
    aggs = [metric(kind, field) for kind, field in TABLE_METRICS] + [terms(field, size, "bucket")]
    for n, agg in enumerate(aggs, start=1):
        agg["id"] = str(n)
    return {"title": title, "type": "table", "aggs": aggs,
            "params": {"perPage": 10, "percentageCol": "", "showMetricsAtAllLevels": False,
                       "showPartialRows": False, "showTotal": False, "totalFunc": "sum"}}

def chart_vis(title, chart_type, query, bucket):
    # The series and the value axis both name the metric by id and label; the rest of this block is
    # the default the editor writes for that chart type, kept verbatim rather than trimmed.
    label = "Avg durationMs"
    aggs = [metric(*CHART_METRIC),
            date_histogram(bucket[1]) if bucket[0] == "date_histogram" else terms(bucket[1], 20, "segment")]
    for n, agg in enumerate(aggs, start=1):
        agg["id"] = str(n)
    series = {"data": {"id": "1", "label": label}, "drawLinesBetweenPoints": True, "lineWidth": 2,
              "mode": "stacked", "show": True, "showCircles": True, "type": chart_type,
              "valueAxis": "ValueAxis-1"}
    if chart_type == "area":
        series["interpolate"] = "linear"
    return {"title": title, "type": chart_type, "aggs": aggs,
            "params": {"addLegend": True, "addTimeMarker": False, "addTooltip": True,
                       "categoryAxes": [{"id": "CategoryAxis-1",
                                         "labels": {"filter": True, "show": True, "truncate": 100},
                                         "position": "bottom", "scale": {"type": "linear"},
                                         "show": True, "style": {}, "title": {}, "type": "category"}],
                       "grid": {"categoryLines": False},
                       # The bar editor hides the per-bar labels; the area editor leaves them on.
                       "labels": {} if chart_type == "area" else {"show": False},
                       "legendPosition": "right",
                       "seriesParams": [series],
                       "thresholdLine": {"color": "#E7664C", "show": False, "style": "full",
                                         "value": 10, "width": 1},
                       "times": [],
                       "type": chart_type,
                       "valueAxes": [{"id": "ValueAxis-1",
                                      "labels": {"filter": False, "rotate": 0, "show": True,
                                                 "truncate": 100},
                                      "name": "LeftAxis-1", "position": "left",
                                      "scale": {"mode": "normal", "type": "linear"},
                                      "show": True, "style": {}, "title": {"text": label},
                                      "type": "value"}]}}

def write(kind, obj_id, obj, converge="yes"):
    path = f"{out}/{obj_id}.json"
    with open(path, "w") as fh:
        json.dump(obj, fh)
        fh.write("\n")
    bulk.append(dict(type=kind, id=obj_id, **obj))
    lines.append(f"{kind}\t{obj_id}\t{path}\t{converge}")
    return obj_id

panels = []
for i, (title, query, field, size) in enumerate(TABLES):
    vis_id = write("visualization", slug(title),
                   {"attributes": {"title": title, "description": "",
                                   "visState": json.dumps(table_vis(title, query, field, size)),
                                   "uiStateJSON": "{}", "version": 1,
                                   "kibanaSavedObjectMeta": {"searchSourceJSON": json.dumps(
                                       {"query": {"query": query or "", "language": "kuery"},
                                        "filter": [],
                                        "indexRefName": "kibanaSavedObjectMeta.searchSourceJSON.index"})}},
                    # The reference has to be in the PUT payload too, not just the bulk-create one: a
                    # PUT replaces the whole object, so omitting it here silently unbinds the panel.
                    "references": [{"name": "kibanaSavedObjectMeta.searchSourceJSON.index",
                                    "type": "index-pattern", "id": pattern_id}]})
    panels.append((vis_id, GRID[i]))

for j, (title, chart_type, query, bucket) in enumerate(CHARTS):
    i = len(TABLES) + j
    vis_id = write("visualization", slug(title),
                   {"attributes": {"title": title, "description": "",
                                   "visState": json.dumps(chart_vis(title, chart_type, query, bucket)),
                                   "uiStateJSON": "{}", "version": 1,
                                   "kibanaSavedObjectMeta": {"searchSourceJSON": json.dumps(
                                       {"query": {"query": query or "", "language": "kuery"},
                                        "filter": [],
                                        "indexRefName": "kibanaSavedObjectMeta.searchSourceJSON.index"})}},
                    "references": [{"name": "kibanaSavedObjectMeta.searchSourceJSON.index",
                                    "type": "index-pattern", "id": pattern_id}]})
    panels.append((vis_id, GRID[i]))

# The dashboard binds its panels by reference too — panelsJSON holds a panelRefName, never an id.
grid_panels = [{"panelIndex": str(n + 1),
                "gridData": {"x": x, "y": y, "w": w, "h": h, "i": str(n + 1)},
                "version": "2", "panelRefName": f"panel_{n}"}
               for n, (_, (x, y, w, h)) in enumerate(panels)]
write("dashboard", "nj-pipeline-health",
      {"attributes": {"title": "NetJournal — pipeline health",
                      "description": "How long collection, annotation and search took, and what failed.",
                      "panelsJSON": json.dumps(grid_panels),
                      "optionsJSON": json.dumps({"darkTheme": False, "hidePanelTitles": False,
                                                 "useMargins": True}),
                      "version": 1},
       "references": [{"name": f"panel_{n}", "type": "visualization", "id": vid}
                      for n, (vid, _) in enumerate(panels)]},
      )

write("index-pattern", pattern_id,
      {"attributes": {"title": pattern_title, "timeFieldName": time_field}}, converge="no")

with open(f"{out}/_bulk.json", "w") as fh:
    json.dump(bulk, fh)

print("\n".join(lines))
PY
)

# ── Pass 1: mint the ids that are missing ───────────────────────────────────────────────────────
# A per-object 409 inside this 200 just means the id is already there; pass 2 settles the content.
curl -s -o /tmp/osd-bulk.json -w '' -X POST "$OSD/api/saved_objects/_bulk_create" \
  -H 'osd-xsrf: true' -H 'Content-Type: application/json' --data-binary @/tmp/osd/_bulk.json || true

# ── Pass 2: converge the content, and fail loudly if a payload is wrong ─────────────────────────
while IFS=$'\t' read -r type id path converge; do
  [[ -z "$type" ]] && continue
  [[ "$converge" == "no" ]] && { echo "opensearch-dashboards-setup: index pattern $id — created if absent, left AS-IS otherwise"; continue; }
  code=$(curl -s -o /tmp/osd-out.json -w '%{http_code}' -X PUT \
    -H 'osd-xsrf: true' -H 'Content-Type: application/json' \
    --data-binary "@$path" "$OSD/api/saved_objects/$type/$id?overwrite=true")
  if [[ "$code" == "200" || "$code" == "201" ]]; then
    echo "opensearch-dashboards-setup: ok $type $id"
  else
    echo "opensearch-dashboards-setup: FAILED $type $id (HTTP $code)" >&2
    cat /tmp/osd-out.json >&2 || true
    exit 1
  fi
done <<< "$manifest"

echo "opensearch-dashboards-setup: done against $OSD"