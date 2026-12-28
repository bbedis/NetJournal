# 📊 NetJournal — Grafana Dashboards

Operational notes for the provisioned Grafana dashboards: what exists, how it is
loaded, and how to deploy it to another server. Written 2026-12-28.

## What is provisioned

Seven dashboards, file-provisioned from this repo (the repo is the source of
truth), all in the Grafana folder **NetJournal**. Panels read the datasource by
the *name string* `"Prometheus"` — see caveats below.

| File | uid | Panels |
|---|---|---|
| `netjournal-rabbitmq.json` | `netjournal-rabbitmq` | Ready / unacked messages, consumers, channels, message rates, Erlang memory & disk |
| `netjournal-postgres.json` | `netjournal-postgres` | Exporter up, database size, active backends by state, deadlocks, buffer cache hit ratio, transaction rates, largest user tables |
| `netjournal-services.json` | `netjournal-services` | HTTP request rate & p95 & 5xx by service, GC heap gen2, thread pool queue, unhandled exceptions, CPU & working set, live Kestrel / SignalR connections |
| `netjournal-observability.json` | `netjournal-observability` | Scrape targets & duration, samples scraped, OTel Collector goroutines & heap, Prometheus self-telemetry |
| `netjournal-pipeline.json` | `netjournal-pipeline` | Collector → Annotator → Indexer: ready backlog, in-flight (unacked), consumers, published / delivered / acked rates |
| `netjournal-prometheus.json` | `netjournal-prometheus` | Prometheus self: head series & chunks, active queries, targets up, sample ingest rate, process memory, config reload failures |
| `netjournal-llm.json` | `netjournal-llm` | LLM calls **as seen from our services only** (client-side): call count, 429+5xx, call rate by service & status, p95 latency, in-flight calls |

How they load:

- `docker/monitoring/grafana/provisioning/dashboards/dashboards.yml` — provider
  `netjournal`, folder `NetJournal`, path `/etc/grafana/provisioning/dashboards`,
  `updateIntervalSeconds: 30`, `allowUiUpdates: true`. Grafana reconciles the
  folder every 30 s; a container restart forces it immediately.
- `docker/monitoring/grafana/provisioning/datasources/datasources.yml` —
  provisions the `Prometheus` and `Jaeger` datasources **by name, with no
  `uid`**. Do not add a `uid` to an already-provisioned datasource: Grafana
  cannot migrate a provisioned datasource's uid in place and enters a Failed
  state (hit 2026-12-27, reverted same day).
- `docker-compose.dev.yml` mounts `./docker/monitoring/grafana/provisioning`
  read-only at `/etc/grafana/provisioning`.

## Deploying to another server

Pick **one** mechanism per server; the two fight (see caveats).

### 1. File provisioning (what this repo does — recommended)

Point the target's Grafana at the same directory. In its compose file:

```yaml
  grafana:
    image: grafana/grafana:12.4.18
    volumes:
      - /path/to/checkout/docker/monitoring/grafana/provisioning:/etc/grafana/provisioning:ro
      - grafana-data:/var/lib/grafana
```

If the target already runs Grafana with its own provisioning dir, copy the
`dashboards/` and `datasources/` subfolders into it instead. Dashboards appear
under the folder **NetJournal** within ~30 s (or on restart).

### 2. HTTP API (target whose files you cannot mount)

```bash
G=http://target:3000
TOKEN=<service-account token: Administration → Service accounts on that Grafana>
curl -s -X POST $G/api/folders -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d '{"uid":"netjournal","title":"NetJournal"}'
for f in docker/monitoring/grafana/provisioning/dashboards/netjournal-*.json; do
  jq -c '{dashboard: ., folderUid: "netjournal", overwrite: true}' "$f" \
  | curl -s -X POST $G/api/dashboards/db -H "Authorization: Bearer $TOKEN" \
      -H 'Content-Type: application/json' -d @-
done
```

Every JSON carries a stable `uid`, so re-running updates in place. Verify:
`curl -s -H "Authorization: Bearer $TOKEN" $G/api/search?type=dash-db`.

### Caveats

- **Datasource name coupling**: panels resolve `"Prometheus"` by name. On the
  target, deploy `datasources.yml` too, or ensure a datasource named exactly
  `Prometheus` exists — otherwise every panel errors.
- **Do not mix mechanisms for the same uid**: the file provider is the source
  of truth and re-asserts the files on each reload, so API-written edits to a
  provisioned dashboard are reverted at the next reconcile. (Documented
  Grafana provisioning semantics; not tested on a target server.)
- **Empty graphs ≠ broken deploy**: panels show data only if the target's
  Prometheus scrapes those targets. Check its Targets page first.
- **`netjournal-llm.json` is stack-specific**: its queries filter
  `server_address=~"host.docker.internal|192.168.1.43"` (LM Studio :1234 /
  Ollama :11434 on this stack). Edit that regex per server.
- **RabbitMQ panels are aggregated, not per-queue**: this RabbitMQ image
  (3.13-management) exposes no `queue` label on queue metrics (verified
  2026-12-27: one series per metric, labels `instance`/`job` only). Panel
  titles say "(all queues)" for that reason.

## Known gaps (as of 2026-12-28)

- **OpenSearch**: no exporter and no Grafana datasource plugin — no dashboard.
- **Host metrics**: no node_exporter — no CPU/disk/memory of the machines.
- **Traces**: the Jaeger datasource is provisioned but no trace panel is
  built; MassTransit OTel instrumentation is partial.
- **LLM server-side**: neither LM Studio nor Ollama exposes a Prometheus
  endpoint (verified 2026-12-28: `GET /metrics` returns an error-JSON body with
  HTTP 200 on :1234, `404 page not found` on :11434). GPU load, queue depth and
  token throughput of the model server are not scrapable with this stack;
  `netjournal-llm.json` is client-side only.
- **Kubernetes manifests** in the repo have never been applied anywhere; do not
  treat them as a working deployment target.