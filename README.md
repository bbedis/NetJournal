# NetJournal

NetJournal is a self-hosted, autonomous news and financial intelligence monitoring application. It aggregates approximately 2,000 articles per cycle from various free and open sources (RSS feeds, public APIs, simple web scraping). 

Each collected article is automatically enriched using a local Large Language Model (Ollama), which extracts structured metadata (companies, people, countries, cities, events, dates, and tags). These enriched articles are stored in a PostgreSQL database and indexed in OpenSearch to enable fast, advanced faceted searches.

---

## 🚀 Key Features

* **Autonomous Article Aggregation**: Fetches and deduplicates up to 2,000 articles per cycle using intelligent rate limiting, backoff policies, and round-robin scheduling.
* **Local LLM Enrichment**: Processes text locally using Ollama (running Mistral 7B or Llama 3 8B) to extract structured JSON metadata without third-party API costs.
* **Faceted Search**: Fast and precise search powered by OpenSearch with dynamic category counts (companies, locations, dates, tags).
* **Modern UI**: A responsive, premium frontend designed with Angular 21 and Material Design 3.
* **Microservice Architecture**: Asynchronous, event-driven microservices designed with Clean Architecture in .NET 10.
* **Local Kubernetes Deployment**: Orchestrated via K8s (kubeadm) with automated scaling (HPA) and CI/CD pipelines.

---

## 🛠️ Tech Stack

### Backend
* **Runtime**: .NET 10 / C# 14
* **Design Patterns**: Clean Architecture, Event-Driven, Custom In-Memory Dispatcher (no MediatR)
* **Libraries**: Dapper (PostgreSQL data access), Polly (Rate limiting, retries)

### Frontend
* **Framework**: Angular 21
* **Design System**: Material Design 3 (M3)
* **Testing**: Vitest (Unit Tests), Cypress (E2E Tests)

### Infrastructure & Services
* **Message Broker**: RabbitMQ (Topic Exchange topology)
* **Database**: PostgreSQL (using JSONB fields and GIN indexes)
* **Search Engine**: OpenSearch (aggregations & full-text index)
* **Local LLM Engine**: Ollama (StatefulSet with local model cache volume)
* **Containerization**: Docker & Kubernetes (Kubeadm, Calico CNI, Metrics Server, HPA)
* **CI/CD**: Azure Pipelines (pushing to GitHub Container Registry - GHCR)

---

## 🏗️ Architecture & Message Flow

Communication between services is entirely asynchronous, decoupled by **RabbitMQ**.

```mermaid
graph TD
    Collector[NetJournal.Collector <br> K8s CronJob] -->|1. Store Raw| Postgres[(PostgreSQL)]
    Collector -->|2. Publish ID 'collector.ready'| RabbitMQ[RabbitMQ Event Bus]
    
    RabbitMQ -->|3. Consume ID| Annotator[NetJournal.Annotator <br> Replicas: 2]
    Annotator -->|4. Get Raw Content by ID| Postgres
    Annotator -->|5. Enrich Content| Ollama[Ollama LLM <br> Local Mistral/Llama3]
    Annotator -->|6. Update Metadata JSONB| Postgres
    Annotator -->|7. Publish Metadata 'annotator.done'| RabbitMQ
    
    RabbitMQ -->|8. Consume Metadata| Indexer[NetJournal.Indexer]
    Indexer -->|9. Get Annotated Content by ID| Postgres
    Indexer -->|10. Index Document| OpenSearch[(OpenSearch)]
    
    Angular[NetJournal Frontend <br> Angular 21] <-->|11. Search & Filter| SearchAPI[NetJournal.Search API <br> .NET 10]
    SearchAPI <-->|12. Query| OpenSearch
```

### Complete Step-by-Step Workflow

1. **Collection & De-duplication (NetJournal.Collector)**:
   - The Collector runs on a schedule (e.g., every 6 hours) and crawls all configured RSS feeds, APIs, and scraped sources.
   - It normalizes incoming articles and queries PostgreSQL to discard duplicate URLs (via a SHA256 URL hash index check).
   - All **new** articles are inserted into PostgreSQL in bulk with status `pending_annotation`.
   - For each newly inserted article, the Collector publishes a `collector.ready` event containing **only the `articleId`** to RabbitMQ.

2. **AI Enrichment (NetJournal.Annotator)**:
   - The Annotator consumes `collector.ready` messages.
   - It fetches the corresponding article raw content **from PostgreSQL** by its ID.
   - It prompts the local Ollama LLM (`mistral` or `llama3`) to extract structured entities (companies, persons, countries, cities, events, dates, tags) as JSON.
   - It updates the article record in PostgreSQL: changes status to `annotated` and writes the entities into the `metadata` JSONB column.
   - Finally, it publishes an `annotator.done` event containing the article ID and the extracted metadata to RabbitMQ.

3. **Search Indexing (NetJournal.Indexer / NetJournal.Search)**:
   - The Indexer consumes `annotator.done` messages.
   - It retrieves the fully enriched article from PostgreSQL and indexes it into OpenSearch.
   - Users search and filter articles on the frontend, which queries the Search API. The Search API communicates with OpenSearch to serve fast full-text queries and dynamic category counts (facets).

---

## 📂 Project Structure

```
NetJournal/
├── src/
│   ├── backend/
│   │   ├── NetJournal.sln                     # Main .NET Solution
│   │   ├── NetJournal.Shared/                 # Shared domain contracts & custom dispatcher
│   │   ├── NetJournal.Collector/              # Article harvester service
│   │   ├── NetJournal.Annotator/              # Metadata extractor using Ollama
│   │   ├── NetJournal.Search/                 # ASP.NET Search API
│   │   └── *.Tests/                           # Unit and Integration test suites
│   └── frontend/
│       └── netjournal-app/                    # Angular 21 web application
├── k8s/                                       # Kubernetes deployment manifests
├── docker/                                    # Dockerfiles and Nginx configurations
└── docker-compose.dev.yml                     # Local development Docker compose stack
```

---

## ⚙️ Getting Started

### Prerequisites
* **Docker** & **Docker Compose**
* **.NET 10 SDK** (for backend development)
* **Node.js 22** & **npm** (for frontend development)

### Running Locally with Docker Compose
To boot up the infrastructure (Postgres, RabbitMQ, OpenSearch, Ollama) and local services:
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
2. The setup utilizes local persistent volumes (PV/PVC) for PostgreSQL and Ollama's model storage (50Gi to cache the LLMs).
3. Auto-scaling (HPA) triggers extra replicas for `search` and `annotator` services based on real-time resource usage.