# Sprint 0 – Infrastructure & Shared Architecture

## Goal
Establish the foundation: Docker Compose for local dev, .NET 10 solution, shared Dispatcher library, PostgreSQL schema, RabbitMQ topology, and initial tests.

## 1. Docker Compose
Create `docker-compose.dev.yml` in project root:
````yaml
version: "3.8"
services:
  postgres:
    image: postgres:15
    environment:
      POSTGRES_USER: netjournal
      POSTGRES_PASSWORD: netjournal
      POSTGRES_DB: netjournal
    volumes:
      - pgdata:/var/lib/postgresql/data
  rabbitmq:
    image: rabbitmq:3-management
    ports:
      - "15672:15672"
  ollama:
    image: ollama/ollama:latest
    ports:
      - "11434:11434"
volumes:
  pgdata:
````

### Run
```bash
docker-compose -f docker-compose.dev.yml up -d
````

## 2. .NET 10 Solution
```bash
# Root
mkdir src && cd src

dotnet new sln -n NetJournal

dotnet new webapi -n NetJournal.Api

dotnet new classlib -n NetJournal.Shared

# Add to solution

dotnet sln add src/backend/NetJournal.Api/NetJournal.Api.csproj

dotnet sln add src/backend/NetJournal.Shared/NetJournal.Shared.csproj
````

## 3. Shared Dispatcher
Add to `src/backend/NetJournal.Shared/Dispatcher.cs`:
````csharp
public interface ICommand<TResult> { }
public interface IQuery<TResult> { }

public interface ICommandHandler<TCommand, TResult> where TCommand : ICommand<TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken ct);
}

public interface IQueryHandler<TQuery, TResult> where TQuery : IQuery<TResult>
{
    Task<TResult> HandleAsync(TQuery query, CancellationToken ct);
}

public interface IDispatcher
{
    Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default);
    Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default);
}
````

Register via Scrutor in `src/backend/NetJournal.Api/Program.cs` of the API project:
````csharp
builder.Services.Scan(scan => scan
    .FromAssembliesOf(typeof(Dispatcher))
    .AddClasses(c => c.AssignableTo(typeof(ICommandHandler<,>))
        .AddClasses(c => c.AssignableTo(typeof(IQueryHandler<,>)))
    .UsingRegistrationStrategy(RegistrationStrategy.Replace)
    .WithTransientLifetime());

builder.Services.AddSingleton<IDispatcher, Dispatcher>();
````

## 4. PostgreSQL Schema
Create `src/backend/NetJournal.Api/Infrastructure/Db/Articles.sql`:
````sql
CREATE TABLE articles (
    id UUID PRIMARY KEY,
    title TEXT NOT NULL,
    content TEXT,
    url TEXT UNIQUE NOT NULL,
    source_name TEXT,
    published_at TIMESTAMP,
    collected_at TIMESTAMP DEFAULT NOW(),
    status TEXT DEFAULT 'pending_annotation',
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMP DEFAULT NOW(),
    updated_at TIMESTAMP
);

CREATE INDEX idx_status ON articles(status);
CREATE INDEX idx_published ON articles(published_at DESC);
CREATE INDEX idx_metadata_gin ON articles USING GIN (metadata);
````

Run migrations via EF Core or plain `psql`.

## 5. RabbitMQ Topology
In `src/backend/NetJournal.Api/Infrastructure/Messaging/Topology.cs`:
````csharp
public static class Topology
{
    public const string Exchange = "topic:netjournal.events";
    public const string CollectorReady = "collector.ready";
    public const string AnnotatorDone = "annotator.done";
}
````

Publish/consume using `RabbitMQ.Client`.

## 6. Tests
- Unit tests (TDD, BDD) for Dispatcher using NSubstitute, FluentAssertion, Bogus, etc...
- Integration tests with Testcontainers for Postgres and RabbitMQ.

### Example Test
````csharp
[Fact]
public async Task Dispatcher_Should_Invoke_Handler()
{
    var mock = new Mock<ICommandHandler<TestCommand, TestResult>>();
    mock.Setup(h => h.HandleAsync(It.IsAny<TestCommand>(), It.IsAny<CancellationToken>()))
        .ReturnsAsync(new TestResult());

    var services = new ServiceCollection();
    services.AddSingleton<IDispatcher, Dispatcher>();
    services.AddTransient<ICommandHandler<TestCommand, TestResult>>(_ => mock.Object);

    var provider = services.BuildServiceProvider();
    var dispatcher = provider.GetRequiredService<IDispatcher>();
    await dispatcher.SendAsync(new TestCommand());

    mock.Verify(h => h.HandleAsync(It.IsAny<TestCommand>(), It.IsAny<CancellationToken>()), Times.Once());
}
````

## Verification Steps
1. Run `docker-compose -f docker-compose.dev.yml up -d`.
2. Run `dotnet build`.
3. Run `dotnet test`.
4. Publish a test message to `collector.ready` via `RabbitMQ.Client` and confirm a consumer receives it.
5. Query PostgreSQL to confirm the table exists.

---

**Next**: Implement Collector service (Sprint 1).
