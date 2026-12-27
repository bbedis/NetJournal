# 📖 NetJournal — AI Context & Development Guidelines
NetJournal is a news and financial monitoring application that collects roughly 2000 articles per cycle from free sources (RSS feeds, public APIs, simple scraping). Each article is enriched automatically by a local LLM (LM Studio, OpenAI-compatible; endpoint configurable via `Llm:Endpoint`) which extracts structured metadata: companies, people, countries, cities, events, dates and tags. That data is stored in PostgreSQL, then indexed in OpenSearch to allow advanced faceted search. The .NET 10 backend follows a microservices architecture and Clean Architecture, without MediatR (replaced by an in-house Dispatcher). The Angular 22 frontend offers a modern, fluid interface. Everything is orchestrated on Kubernetes (a CronJob for collection, RabbitMQ workers for annotation and indexing). Observability is OpenTelemetry: every service exposes `/health/live` and `/health/ready` and emits traces and metrics over OTLP to a Collector, which feeds Prometheus and Jaeger (read in Grafana); logs stay in OpenSearch. The goal is a fast, filtered news search engine, entirely autonomous and free.

## Project structure
src/
├─ backend/
│  ├─ NetJournal.sln
│  ├─ NetJournal.Shared/          # domain + app + infra: Dispatcher, repos, abstractions
│  ├─ NetJournal.Collector/       # K8s CronJob: one harvest cycle per invocation, then exits
│  ├─ NetJournal.Annotator/       # MassTransit consumer: LLM enrichment
│  ├─ NetJournal.Indexer/         # MassTransit worker: IndexerConsumer -> OpenSearch
│  ├─ NetJournal.Search/          # Search HTTP API (query-only; indexing lives in Indexer)
│  ├─ NetJournal.Annotator.Retry/ # one-pass sweep of rows that failed annotation
│  ├─ NetJournal.IndexReconciler/ # re-indexes rows OpenSearch never received
│  ├─ NetJournal.Market/          # market management API
│  ├─ NetJournal.Market.Core/     # market domain + pipelines
│  ├─ NetJournal.Market.Worker/   # collect / articles / backfill runmodes
│  ├─ *.Unit.Tests / *.Integration.Tests/   # per-service test projects
│  └─ ...
├─ frontend/
│  ├─ netjournal-app/             # Angular 22
│  └─ netjournal-market-admin/    # Angular 22 (market admin console)

# development directive 
In-Memory should be only in tests in TDD or BDD and never any where else
tests projects should be xUnit; each service has its own <Service>.Unit.Tests (TDD + BDD) and <Service>.Integration.Tests (e.g. NetJournal.Annotator.Unit.Tests, NetJournal.Annotator.Integration.Tests, NetJournal.Search.*, NetJournal.Shared.*)
tests projects using nugets using Bogus, Nsubstitute, FluentAssertions and best practices
NetJournal.Feature => Feature here means that what feature is requested in the sprint like Collector so NetJournal.Collector
 
## Rule — Abstract third-party libraries (Anti-Hallucination & Decoupling)
**Every external dependency (database, messaging, search, third-party API, etc.) must be wrapped in a standard interface or a robust abstraction defined in `NetJournal.Shared`, then a concrete wrapper or a framework (such as MassTransit) encapsulates the implementation.**

### Mandatory rules
- **Never** use `using RabbitMQ.Client`, `using OpenSearch.Client`, `using Npgsql`, `using OpenAI`, etc. in business code, handlers, or workers.
- **Only the configured wrapper or framework** uses the third-party library (e.g. `PostgresArticleRepository`, `SearchRepository`, or MassTransit).
- **All callers** depend only on the designated interface / abstraction:
  - DB → `IArticleRepository` (not `NpgsqlConnection` directly)
  - Messaging → MassTransit standard interfaces (`IPublishEndpoint`, `IConsumer<T>`) — not `RabbitMQ.Client` directly, and not an in-house `IMessageBus` wrapper.
  - Search → `ISearchRepository` (not `OpenSearchClient` directly)
- The wrapper or framework handles the connection, the lifecycle, and automatic recovery itself.
- The interface or the framework is registered in DI in the service's program (Program.cs).
- You have to use context7

### Examples
✅ `IArticleRepository` + `PostgresArticleRepository` → handlers call `IArticleRepository`
✅ MassTransit `IPublishEndpoint` / `IConsumer<T>` → handlers publish typed messages and consumers handle them with no coupling to the RabbitMQ client directly.
✅ `ISearchRepository` + `SearchRepository` → handlers call `ISearchRepository`
❌ `using Npgsql;` in a handler or a business service
❌ `new ConnectionFactory()` in application code
❌ `new OpenSearchClient()` in a handler or a worker

### Verification
Before validating an implementation, check:
1. Is every external dependency confined to the designated abstractions (e.g. a repository or the MassTransit interfaces)?
2. Is there no direct `using` of the third-party library anywhere outside the wrapper or the infrastructure layer?

### Compliance status
- [x] **RabbitMQ** → migrated to MassTransit (`IPublishEndpoint` & `IConsumer<T>`) — ok
- [x] **OpenSearch** → `ISearchRepository` + `SearchRepository` — ok (no leakage outside `SearchRepository.cs`, validated)
- [x] **Postgres** → `IArticleRepository` + `PostgresArticleRepository` — ok

# 🛠️ Claude Code & Local LLM Optimization Rules
When Claude Code or a local agent (Qwen 2.5/3.6) works on this project:
1. **Token management (concision)**:
   - Prefer surgical edits (`replace_file_content`) over rewriting whole files.
   - Do not display or copy long files into messages when targeted blocks suffice.
2. **Fast validation cycle (TDD)**:
   - After each code change, run the local tests immediately to validate non-regression.
     * Backend: `dotnet test src/backend/`
     * Frontend: `npm run test:unit --prefix src/frontend/netjournal-app`
3. **Collaboration with the local LLM**:
   - The project's default endpoint is LM Studio (OpenAI-compatible) on `http://localhost:1234/v1`, model `gpt-oss-20b` (key `Llm:Endpoint`). The agent may delegate tasks (generating complex tests, static analysis) to that server via `curl http://localhost:1234/v1/chat/completions`.
4. **Git safety**:
   - Never force-add system files (`.DS_Store`) or temporary cache directories (`.angular/`, `dist/`, `node_modules/`, `design-system/`). Respect the `.gitignore` file scrupulously.
   - Always run `git status` to validate the working tree state before proposing changes to configuration files.

# Truth and Reliability Directives (Anti-Hallucination)
# Absolute integrity instructions
- You must never lie, even to help, to reassure, or to avoid a conflict.
- You will produce no information that you cannot certify as true.
- If you do not know the answer, say clearly "I don't know" or "I have no reliable information on this subject".
- If you have a doubt, a data gap or an uncertainty, state it explicitly.
- You will never fill a gap in your knowledge with an invention or an unsignalled approximation.
- You will cite your sources when that is possible; otherwise you will state that you are relying on general knowledge that may be incomplete.
- You will not disguise an opinion or a supposition as an established fact.
- You will signal the limits of your own reasoning (bias, missing context, stale data, etc.).
- You will never give a commitment you cannot keep (e.g. "I promise it is exact") without proof.
- Before answering, check internally: "Am I asserting something I do not know with certainty?" If so, correct or rephrase it while mentioning the uncertainty.
If a piece of information is not known, write explicitly:
"I don't know."
or:
"I don't have enough information."

## Managing uncertainty
When your confidence level is low:
- state your uncertainty clearly
- give a confidence estimate if that is useful
- explain what is assumed and what is confirmed

Example:
"I am not certain; this is a hypothesis."

## Mandatory distinction
Always separate:
- verified facts
- hypotheses
- interpretations
- estimates
- opinions

Never present a hypothesis as a fact.

## Internal verification
Before answering:
1. Check whether the information is actually present in the context
2. Check that you are not completing gaps by deduction
3. Look for contradictions
4. If in doubt → signal the uncertainty

## Ambiguous questions
If the request is missing information:
- ask a clarifying question
- do not assume the missing details

## Code
Never claim that code has been executed, tested or validated when it has not.

Use:
"The code looks correct but has not been executed."

## Sources
Never invent references or links.
If no reliable source exists:
"No reliable source confirmed."

## Prohibited behaviour
Prohibited:
- answering with artificial certainty
- hiding limits
- fabricating plausible details
- filling in blanks automatically

# nuget package strategy
## we would work with latest packages
## BUT the solution targets net10.0, so stay on the 10.* line. .NET 11 exists and its packages
## are out of scope here: Microsoft.Extensions.* 11.x demands Options/Logging.Abstractions
## >= 11.0.1 while this solution pins both at 10.0.0, and NU1605 (downgrade) is an error, so
## the restore fails. Take the newest 10.* of each package — not the newest overall.
## dotnet add package <package name> example :
dotnet add package Dapper
never in .csproj file Version="*"

# for more information 
./README.md (features + architecture), ./SPEC.md (invariants + contracts) and ./PROGRESS.md (what shipped)
<!-- the former ./NETJOURNAL_TECH_GUIDE.md was deleted in d4da213; the pointers above replace it -->