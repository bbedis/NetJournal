# NetJournal

NetJournal is a self-hosted, autonomous news and financial intelligence monitoring application. It aggregates approximately 2,000 articles per cycle from various free and open sources (RSS feeds, public APIs, simple web scraping). 

Each collected article is automatically enriched using an external OpenAI-compatible LLM (a local Ollama/LM Studio server by default, or a hosted model like GPT, pointed to via `Llm:Endpoint`), which extracts structured metadata (companies, people, countries, cities, events, dates, and tags). These enriched articles are stored in a PostgreSQL database and indexed in OpenSearch to enable fast, advanced faceted searches.

**📊 Current Status:** All core features complete and verified. See [PROGRESS.md](./PROGRESS.md) for latest test results, resolved issues, and runtime state.

---

## 🚀 Key Features

* **Autonomous Article Aggregation**: Fetches and deduplicates up to 2,000 articles per cycle using intelligent rate limiting, backoff policies, and round-robin scheduling.
* **External LLM Enrichment**: Processes text via an OpenAI-compatible server — a local Ollama/LM Studio instance by default (free, no API cost) or a hosted model like GPT — to extract structured JSON metadata; the endpoint is a per-environment config (`Llm:Endpoint`).
* **Market Intelligence** (`NetJournal.Market`): collects market quotes for stocks, world indices and commodities (gold, oil) from free providers, then has the local LLM write daily bilingual (FR/EN) notes explaining each significant move — grounded in the quotes *and* in the news articles NetJournal already collects. A candidate is written **only** when at least one collected article can explain the move; with no source, generation is skipped (or a regeneration is cancelled and the console told), never filled in from market data alone.
* **Market Admin Console** (`market-admin`): a separate Angular app to manage providers, instruments, quotes and the AI-written articles, with live push over SignalR.
* **Faceted Search**: Fast and precise search powered by OpenSearch with dynamic category counts (companies, locations, dates, tags) and paged results.
* **Modern UI**: A responsive, premium frontend designed with Angular 22 and Material Design 3.
* **Microservice Architecture**: Asynchronous, event-driven microservices designed with Clean Architecture in .NET 10.
* **Local Kubernetes Deployment**: Orchestrated via K8s (kubeadm) with automated scaling (HPA) and CI/CD pipelines.

---

## 🛠️ Tech Stack

### Backend
* **Runtime**: .NET 10 / C# 14
* **Design Patterns**: Clean Architecture, Event-Driven, Custom In-Memory Dispatcher (no MediatR)
* **Libraries**: Dapper (PostgreSQL data access), Polly (Rate limiting, retries)

### Frontend
* **Framework**: Angular 22
* **Design System**: Material Design 3 (M3)
* **Testing**: Vitest (Unit Tests), Cypress & Playwright (E2E Tests)
* **E2E full production simulation**: `docker-compose.e2e.full.yml` runs the real pipeline end-to-end with **no seed / no mocks**, reusing the prod `ghcr.io/bbedis/netjournal-*` images (Collector → RabbitMQ → Annotator w/ real LLM → OpenSearch → Search API → UI). One-shot: `scripts/run-e2e-full.sh`

### Infrastructure & Services
* **Message Broker**: RabbitMQ (Topic Exchange topology)
* **Database**: PostgreSQL (using JSONB fields and GIN indexes)
* **Search Engine**: OpenSearch (aggregations & full-text index)
* **LLM (external, per-env)**: any OpenAI-compatible server — local Ollama/LM Studio or a hosted model (GPT) via `Llm:Endpoint`; no inference runtime deployed in the cluster
* **Containerization**: Docker & Kubernetes (Kubeadm, Calico CNI, Metrics Server, HPA)
* **Observability**: OpenTelemetry (OTLP) → Collector → Prometheus (metrics) + Jaeger (traces), read in Grafana. Logs stay in OpenSearch.
* **CI/CD**: Azure Pipelines (pushing to GitHub Container Registry - GHCR)

---

## 🏗️ Architecture & Message Flow

Communication between services is entirely asynchronous, decoupled by **RabbitMQ** (MassTransit).
Typed message records live in `NetJournal.Shared`; no service touches the RabbitMQ client directly.

```mermaid
graph TD
    Collector[NetJournal.Collector <br> K8s CronJob] -->|1. Insert new articles| Postgres[(PostgreSQL)]
    Collector -->|2. ArticleCollected, articleId only| RabbitMQ[RabbitMQ]

    RabbitMQ -->|3. consume, queue 'annotator'| Annotator[NetJournal.Annotator <br> 1 in-flight per host]
    Annotator -->|4. reload raw row by id| Postgres
    Annotator -->|5. extract entities| LLM[External LLM <br> LM Studio/Ollama/GPT]
    Annotator -->|6. status + metadata JSONB| Postgres
    Annotator -->|7. AnnotatorDoneMessage <br> published on success only| RabbitMQ

    RabbitMQ -->|8. consume| Indexer[NetJournal.Indexer]
    Indexer -->|9. reload annotated row| Postgres
    Indexer -->|10. index + mark 'indexed'| OpenSearch[(OpenSearch)]

    Retry[NetJournal.Annotator.Retry <br> single instance] -->|sweep| Postgres
    Retry -->|re-announce stuck rows| RabbitMQ
    Reconciler[NetJournal.IndexReconciler] -->|find rows claiming indexed| Postgres
    Reconciler -->|rewrite from row metadata, no LLM| OpenSearch

    MarketWorker[NetJournal.Market.Worker <br> collect / articles / backfill] -->|MarketArticleRequested <br> one per topic + language| RabbitMQ
    MarketWorker --> Postgres
    RabbitMQ -->|consume, queue 'market-articles' <br> 1 in-flight per host| MarketArticles[NetJournal.Market.Articles <br> N hosts on one queue]
    MarketArticles -->|one LLM pass, one row| Postgres
    MarketArticles -->|MarketChangedMessage <br> 'articles' or 'regenerated'| RabbitMQ
    MarketAPI[NetJournal.Market API] -->|Regenerate button publishes <br> MarketArticleRequested| RabbitMQ
    RabbitMQ -->|consume 'market-changed'| MarketAPI
    MarketAPI -->|SignalR push /hubs/market| Admin[market-admin console]

    Angular[netjournal-app <br> Angular 22] <-->|11. search & facets| SearchAPI[NetJournal.Search API <br> query-only]
    SearchAPI <-->|12. query| OpenSearch
```

### Complete Step-by-Step Workflow

1. **Collection & De-duplication (NetJournal.Collector)**:
   - The Collector runs as a **Kubernetes CronJob** (`*/30 * * * *`) and crawls all configured RSS feeds, APIs, and scraped sources. Per-source cadence lives in `collector_source.cadence_minutes`; the worker wakes on `Collector:PollingIntervalMinutes` (one pass, then exit, when unset — the CronJob contract).
   - It dispatches `CollectArticlesCommand` through the in-house `IDispatcher` (no MediatR), normalizes incoming articles and discards duplicate URLs (SHA256 URL hash index check).
   - All **new** articles are inserted into PostgreSQL with status `pending_annotation`.
   - For each newly inserted article, the Collector publishes an `ArticleCollected` message containing **only the `articleId`**.

2. **AI Enrichment (NetJournal.Annotator)**:
   - The Annotator consumes `ArticleCollected` from the queue `annotator`, with `ConcurrentMessageLimit = 1` per host (a local model can only handle one prompt at a time; throughput scales by adding annotator replicas, not concurrency on one host).
   - It fetches the raw article **from PostgreSQL** by id.
   - It prompts an external OpenAI-compatible LLM (LM Studio by default, or a hosted model via `Llm:Endpoint`) to extract structured entities (companies, persons, countries, cities, events, dates, tags) as JSON.
   - It updates the record in PostgreSQL: status `annotated` + entities in the `metadata` JSONB column — **or status `failed`** if the LLM threw after all retries.
   - It publishes `AnnotatorDoneMessage` (article id + extracted metadata) **only on success**: a `failed` article never reaches the index until a retry succeeds.

3. **Search Indexing (NetJournal.Indexer / NetJournal.Search)**:
   - The Indexer consumes `AnnotatorDoneMessage`, retrieves the enriched article from PostgreSQL, indexes it into OpenSearch and marks the row `indexed`.
   - Users search and filter articles on `netjournal-app`, which queries the **query-only** Search API; the Search API serves fast full-text queries and dynamic category counts (facets) from OpenSearch. Indexing lives in the Indexer, not the Search API.

4. **Safety nets**:
   - **Annotator.Retry** — a publish-only sweep (never scaled past one instance) that re-announces rows stuck in `pending_annotation` (a lost message, or a consumer that was down) as fresh `ArticleCollected` events, so the existing annotate path picks them up. The `failed` status is currently excluded from the sweep in code.
   - **IndexReconciler** — closes the gap between Postgres and OpenSearch: rows claiming `annotated`/`indexed` that the index never received are rewritten **from the metadata already on the row** (no LLM re-run, no meaning change). Batch-capped per pass (`Reconcile:BatchSize`).

5. **Market pipeline** (`NetJournal.Market*`): quotes are collected as before, but *writing an article* is no longer done inside the process that decides an article is due.

   - **The pass that asks** — `NetJournal.Market.Worker` (runmodes `collect` / `articles` / `backfill`) still decides which topics are due, but its `articles` runmode now publishes one `MarketArticleRequested` per (topic, language) that has no row yet, and stops. It performs no LLM call.
   - **The hosts that write** — `NetJournal.Market.Articles` consumes `MarketArticleRequested` from the queue `market-articles`, with `ConcurrentMessageLimit = 1` per host for the same reason the Annotator pins it: one local model cannot serve parallel full-article generations. Throughput scales by adding hosts, not concurrency — `market-articles-a` and `market-articles-b` in compose are two instances of that one queue, and RabbitMQ is the load balancer (Competing Consumers), so no message is written twice and no routing code exists.
   - **The admin's rewrite** — the console's Regenerate button publishes the same message with the `ArticleId` set, because the work is identical; only the sink differs. The API answers immediately and marks the row `regenerating_at` *before* publishing, so the console's spinner survives a reload.
   - **What comes back** — the consumer announces on completion with a `MarketChangedMessage` (`articles`, or `regenerated`); the Regenerate path announces the marker as well as the finished article, so other consoles are not quiet for the whole LLM pass. The Market API consumes `MarketChangedMessage` from `market-changed` and pushes to the admin console over SignalR (`/hubs/market`).

   Note the compose naming, which is not self-evident: the service called `market-articles` is the **publisher** (the Market.Worker image, `MARKET__RUNMODE=articles`), while `market-articles-a` / `-b` are the **consumers** (the Market.Articles image). See [Market Intelligence](#-market-intelligence).

---

## 📈 Market Intelligence

`NetJournal.Market` is a second pipeline that reuses the collected news corpus. It ships as three
images: `NetJournal.Market` (the API), `NetJournal.Market.Worker` (the pipelines, sharing
`NetJournal.Market.Core`) and `NetJournal.Market.Articles` (the article consumers). The worker
picks its pipeline with `MARKET__RUNMODE`:

| Runmode | Image | What it does | Schedule |
|---|---|---|---|
| `collect` | worker | Pulls quotes for stocks, world indices and commodities from free providers | CronJob |
| `articles` | worker | Decides which topics are due and queues one `MarketArticleRequested` per (topic, language); writes nothing itself | CronJob |
| `backfill` | worker | Loads five years of history once, then stops | CronJob |
| *(none)* | api | Serves the management API the admin console talks to | Deployment |
| *(none)* | articles | Consumes `MarketArticleRequested` and writes the note | Deployment (N hosts, one queue) |

**Where the quotes come from.** Sparcero (MiFID II, ~15-minute-delayed EU/UK equities, free
plan) is the primary source for the EU/UK names it covers; Yahoo is the fallback, and EODHD is
third for the five names that carry it. One Sparcero answer can hold the same ISIN under
several currency roots; the provider keeps only the venue's home currency (XLON→GBP,
XCSE→DKK, the European venues→EUR) and scales the LSE GBP line to pence — the unit Yahoo and
EODHD store — so one instrument's series never mixes currencies or units 100× apart.

**How an article is written.** A candidate is only considered when its quote moved at least
`Market:Articles:MinChangePct`. Before anything is queued, the handler looks for collected
articles that can explain the move — by instrument name and symbol, within a few days of the
quote date, matching either the title or an annotation tag. If nothing is found it falls back
to an external provider (GDELT, free and key-less); if that is empty too, **nothing is queued**
and the candidate is skipped. The same rule guards regeneration: with no source, the rewrite is
cancelled and a `MarketChanges.Regenerated` message is published so the console refreshes rather
than showing a note invented from market data alone.

The prompt asks for a dedicated section on *why* the move happened, and a cause may only be
stated when a supplied source states it — naming that source. Every figure must be traceable
to the context block; invented figures are counted, not published.

**Admin console** (`src/frontend/netjournal-market-admin`, port `4201`): manage providers,
instruments, quotes and articles, with live push over SignalR. The review queue shows one row
per topic — the EN and FR notes side by side, with the session's move next to them — so a
translation drift or a unit mismatch is visible at a glance; Regenerate re-queues every
language of the topic in one click (one message per language on the queue), and the
"Regenerating" note clears itself when the last rewrite lands.

> In the dev stack `market-admin` runs as `ng serve` against the working tree. There is no
> production image for it yet (plan T7.1) and no Cypress spec of its own.

---

## 📂 Project Structure

```
NetJournal/
├── src/
│   ├── backend/
│   │   ├── NetJournal.sln                     # Main .NET Solution
│   │   ├── NetJournal.Shared/                 # Domain, dispatcher, repositories, OpenSearch wrapper
│   │   ├── NetJournal.Collector/              # Article harvester service
│   │   ├── NetJournal.Annotator/              # Metadata extractor (LLM via Llm:Endpoint)
│   │   ├── NetJournal.Annotator.Retry/        # One-pass sweep of rows that failed annotation
│   │   ├── NetJournal.Indexer/                # annotator.done -> OpenSearch
│   │   ├── NetJournal.IndexReconciler/        # Re-indexes rows OpenSearch never got
│   │   ├── NetJournal.Search/                 # ASP.NET Search API (query only)
│   │   ├── NetJournal.Market/                 # Market management API
│   │   ├── NetJournal.Market.Core/            # Market domain + pipelines, shared by the worker
│   │   ├── NetJournal.Market.Worker/          # collect / articles / backfill runmodes
│   │   ├── NetJournal.Market.Articles/        # market-articles consumer: one LLM pass per message
│   │   └── *.Unit.Tests / *.Integration.Tests # 13 xUnit test projects
│   └── frontend/
│       ├── netjournal-app/                    # Angular 22 web application
│       └── netjournal-market-admin/           # Angular 22 market admin console
├── k8s/                                       # Kubernetes deployment manifests
├── docker/                                    # Dockerfiles, init-db.sql and seed scripts
├── docker/monitoring/                         # OTel Collector, Prometheus, Grafana provisioning
├── docker-compose.dev.yml                     # Local development stack
├── docker-compose.e2e.full.yml                # End-to-end production simulation
├── docker-compose.collector.real.yml          # Collector against real feeds
└── docker-compose.test.yml                    # Test stack
```

---

## ⚙️ Getting Started

### Prerequisites
* **Docker** & **Docker Compose**
* **.NET 10 SDK** (for backend development)
* **Node.js 22** & **npm** (for frontend development)

### Running Locally with Docker Compose
To boot up the infrastructure (Postgres, RabbitMQ, OpenSearch) and local services:
```bash
docker compose -f docker-compose.dev.yml up -d
```

### Backend Build & Tests
To build the backend solution and run all unit/integration tests:
```bash
cd src/backend
dotnet build
dotnet test
```

### Frontend Build & Tests
To install dependencies, run unit tests, and build the Angular application:
```bash
cd src/frontend/netjournal-app
npm install
npm run test:unit  # Runs Vitest
npm run build      # Production Angular build
```

---

## ☸️ Kubernetes Deployment (Sprint 5)

Deployments are orchestrated via Azure Pipelines to a local `kubeadm` cluster:
1. Manifests are located under the `k8s/` folder.
2. The setup uses local persistent volumes (PV/PVC) for PostgreSQL only — the LLM runs externally, so no model-storage volume is needed.
3. Auto-scaling (HPA) triggers extra replicas for `search` and `annotator` services based on real-time resource usage.
4. Before first deploy or credential rotation, run `scripts/provision-k8s-secrets.sh`; never commit the generated credentials. See [k8s/SECRETS.md](k8s/SECRETS.md).

---

## 📊 Observability

Every service exposes two probes and emits telemetry over OTLP; **nothing scrapes the app**.

| What | Where |
|---|---|
| Grafana (dashboards) | http://localhost:3000 — `admin`/`admin`, then it forces a password change |
| Prometheus (metrics) | http://localhost:9090 — open `/targets` |
| Jaeger (traces) | http://localhost:16686 |

* `GET /health/live` — the process is up; probes nothing, so it stays green while a dependency is down.
* `GET /health/ready` — the dependencies this service actually has (Postgres and/or OpenSearch).
* Prometheus scrapes four targets: the OTel Collector's exporter (`:8889`), `postgres-exporter`,
  RabbitMQ's `rabbitmq_prometheus` plugin — which is **enabled by default** in
  `rabbitmq:3.13-management`, verified live on 2026-12-27 — and Prometheus itself (self-scrape).
* Seven dashboards are provisioned from `docker/monitoring/grafana/provisioning/dashboards/`
  (Pipeline, RabbitMQ, PostgreSQL, .NET Services, Observability, Prometheus self, LLM client-side)
  into the **NetJournal** folder; they load at start and re-read every 30 s. OpenSearch has no
  exporter or Grafana datasource plugin in this stack, so it has no dashboard — a named gap, not
  an oversight.
* None of them hardcodes a service or a queue name: the .NET Services, RabbitMQ and Pipeline
  panels group by `exported_job` or sum across every queue, so a new service or a new queue
  appears without a dashboard edit. The one filter that does name something is the LLM
  dashboard's `server_address`, which is the model host, not a service.
* **Logs are deliberately not in the telemetry stack** — they stay in OpenSearch via Serilog, so
  there is one place to look.
* **Known gap:** MassTransit's OTel instrumentation is not referenced, so trace context does not
  survive a publish/consume boundary. Collector → queue → Annotator appears as two unrelated traces.

Config lives in `docker/monitoring/`; the five monitoring containers are defined in
`docker-compose.dev.yml`. No pipeline service depends on them, so a broken collector costs
observability only.

---

## 📄 License

NetJournal is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 2 of
the License, or (at your option) any later version.

Copyright (C) 2026  Bacem BADIS

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
See the GNU General Public License for more details.

The full text is in [LICENSE](LICENSE).
