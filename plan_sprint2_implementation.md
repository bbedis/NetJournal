# Sprint 2 Plan: Annotator Service

## Context
Sprint 1 built the Collector (RSS scraping, PostgreSQL storage, RabbitMQ publish). Sprint 2 builds the Annotator service: consume `collector.ready` messages, call Ollama LLM for entity extraction, update PostgreSQL with metadata, publish `annotator.done`.

All existing projects build clean. No test failures.

## What needs to be created

### Phase 0: Shared library refactor (prerequisites)

**0.1** Move `Article` entity from `NetJournal.Collector/Domain/Entities/Article.cs` to `NetJournal.Shared/Domain/Entities/Article.cs` (namespace `NetJournal.Shared.Domain.Entities`). Annotator + future Indexer need this.

**0.2** Create `NetJournal.Shared/Domain/Entities/EntityMetadata.cs`:
```csharp
public record EntityMetadata(
    string[] Companies,
    string[] Persons,
    string[] Countries,
    string[] Cities,
    string[] Events,
    string EventDate,
    string[] Tags);
```
All string[] with empty array defaults (not nullable). EventDate is string (format "YYYY-MM-DD").

**0.3** Create `NetJournal.Shared/Domain/Entities/AnnotatorDoneMessage.cs` — record(ArticleId, EntityMetadata) for RabbitMQ message.

**0.4** Move `Topology` from `NetJournal.Collector/Infrastructure/Topology.cs` to `NetJournal.Shared/Infrastructure/Topology.cs`.

**0.5** Move `IArticleRepository` from Collector to Shared, add `UpdateAsync(Article, CancellationToken)`. Keep `PostgresArticleRepository` in Collector.

**0.6** Update all Collector `using` directives from `NetJournal.Collector.Domain.Entities` → `NetJournal.Shared.Domain.Entities`, etc.

### Phase 1: NetJournal.Annotator project

**1.1** Create project `src/backend/NetJournal.Annotator/` (Worker SDK):
- `NetJournal.Annotator.csproj` — references NetJournal.Shared, adds OpenAI + RabbitMQ.Client + Serilog.AspNetCore
- `Program.cs` — DI: IArticleRepository (via Collector's PostgresArticleRepository type), IOllamaClient, IRabbitMqPublisher, IHandler registration, BackgroundService, dispatcher
- `appsettings.json` / `appsettings.Development.json` — Ollama + Postgres + RabbitMQ connection strings

**1.2** `Application/AnnotateCommand.cs`:
- `AnnotateCommand(Guid ArticleId) : ICommand<AnnotateResult>`
- `AnnotateResult(Guid ArticleId, EntityMetadata Metadata)`

**1.3** `Application/AnnotateHandler.cs`:
- Inject `IArticleRepository`, `IOllamaClient`, `IRabbitMqPublisher`
- GetByIdAsync → ExtractAsync → UpdateAsync → PublishAsync → return result
- Throws `NotFoundException` if article missing

**1.4** `Infrastructure/LLM/IOllamaClient.cs`:
- `Task<EntityMetadata> ExtractAsync(string content, CancellationToken ct)`

**1.5** `Infrastructure/LLM/OllamaClient.cs`:
- Use `OpenAI.Chat.ChatClient` with Ollama endpoint `http://localhost:11434/v1`
- Temperature=0, response_format=JsonSchema for EntityMetadata
- Strip markdown code blocks before deserialization
- Deserialize to `EntityMetadata` using source-generated context

**1.6** `Infrastructure/Repositories/AnnotatorPostgresRepository.cs` (implements `IArticleRepository`):
- `UpdateAsync`: SQL `UPDATE articles SET status=@Status, metadata=CAST(@Metadata AS jsonb), updated_at=@UpdatedAt WHERE id=@Id`
- Reuse Dapper pattern from Collector

**1.7** `Infrastructure/Messaging/AnnotateConsumer.cs`:
- RabbitMQ.BasicConsumer subscribing to `collector.ready`
- Deserializes payload to Guid (articleId)
- Dispatches `AnnotateCommand` via IDispatcher

**1.8** `Worker/AnnotateWorker.cs`:
- BackgroundService starting AnnotateConsumer on startup

### Phase 2: Tests

**2.1** `NetJournal.Annotator.Unit.Tests` project (xUnit + NSubstitute + FluentAssertions):
- `AnnotateHandlerTests` — mock IOllamaClient, IArticleRepository, IRabbitMqPublisher. Verify: GetById succeeds → Extract called → Update called → Publish with AnnotatorDoneMessage → result returned
- `AnnotateHandlerTests` — article not found → NotFoundException thrown
- `OllamaClientTests` — mock HTTP → verify JSON parsing + markdown stripping

**2.2** `NetJournal.Annotator.Integration.Tests` project (Testcontainers + xUnit):
- Spin up Postgres + RabbitMQ containers
- Insert article → trigger AnnotateHandler → verify status=annotated + metadata JSONB updated
- Verify `annotator.done` message published with correct entities

### Phase 3: Wiring

**3.1** Update `NetJournal.sln` — add NetJournal.Annotator and both test projects.
**3.2** Update `NetJournal.Collector.Unit.Tests` and `NetJournal.Shared.Integration.Tests` — fix `using` after Article/IArticleRepository/Topology moves.

## Verification
- `dotnet build NetJournal.sln` passes
- `dotnet test NetJournal.sln` passes (all unit + integration tests)
- AnnotateHandler unit test: handler correctly orchestrates repo → LLM → repo → publisher
- Integration test: real Postgres container + real RabbitMQ container end-to-end
