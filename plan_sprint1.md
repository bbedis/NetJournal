# Sprint 1 – Collector Service

## Goal
Implement the Collector microservice that fetches articles from RSS/APIs/scrapers, deduplicates, stores them in PostgreSQL, and publishes a `collector.ready` message to RabbitMQ.

## 1. Project Scaffold
```bash
# From project root
mkdir src/backend/NetJournal.Collector
cd src/backend/NetJournal.Collector

dotnet new worker -n NetJournal.Collector

dotnet sln ../NetJournal.sln add NetJournal.Collector.csproj
```

## 2. Domain Layer
````csharp
// src/NetJournal.Collector/Domain/Entities/Article.cs
public record Article(
    Guid Id,
    string Title,
    string Content,
    string Url,
    string SourceName,
    DateTime PublishedAt,
    DateTime CollectedAt,
    string Status,
    JsonDocument Metadata,
    DateTime CreatedAt,
    DateTime UpdatedAt
);

// Value object for source configuration
public record SourceConfig(string Type, string Url, int RateLimit);
````

## 3. Application Layer
````csharp
// Commands
public record CollectArticlesCommand(int MaxArticles = 2000) : ICommand<CollectResult>;
public record CollectResult(int Retrieved, int New);

// Handlers
public class CollectArticlesHandler : ICommandHandler<CollectArticlesCommand, CollectResult>
{
    private readonly IEnumerable<ISourceReader> _readers;
    private readonly IArticleRepository _repo;
    private readonly IRabbitMqPublisher _publisher;

    public CollectArticlesHandler(IEnumerable<ISourceReader> readers, IArticleRepository repo, IRabbitMqPublisher publisher)
    {
        _readers = readers;
        _repo = repo;
        _publisher = publisher;
    }

    public async Task<CollectResult> HandleAsync(CollectArticlesCommand cmd, CancellationToken ct)
    {
        var all = new List<Article>();
        foreach (var reader in _readers)
        {
            var articles = await reader.FetchAsync(cmd.MaxArticles - all.Count, ct);
            all.AddRange(articles);
        }
        var newArticles = await _repo.InsertUniqueAsync(all);
        foreach (var a in newArticles)
            await _publisher.PublishAsync(Topology.CollectorReady, a);
        return new CollectResult(all.Count, newArticles.Count);
    }
}
````

## 4. Infrastructure Layer
- **Readers**: `RssReader`, `ApiReader`, `Scraper` implementing `ISourceReader`.
- **PostgreSQL Repository**: Use Dapper. Bulk upsert with `ON CONFLICT (url_hash) DO NOTHING`.
- **RabbitMQ Publisher**: Wrap `RabbitMQ.Client`. Publish to exchange `topic:netjournal.events`.
- **Rate Limiting**: Wrap each reader with Polly policies based on `SourceConfig.RateLimit`.

## 5. Program.cs (Worker entry)
```csharp
var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton<IArticleRepository, PostgresArticleRepository>();
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();

builder.Services.AddSingleton<ISourceReader, RssReader>();
builder.Services.AddSingleton<ISourceReader, ApiReader>();
builder.Services.AddSingleton<ISourceReader, Scraper>();

builder.Services.AddSingleton<ICommandHandler<CollectArticlesCommand, CollectResult>, CollectArticlesHandler>();

builder.Services.AddHostedService<CollectWorker>();

var host = builder.Build();
await host.RunAsync();
```

### CollectWorker
```csharp
public class CollectWorker : BackgroundService
{
    private readonly ICommandHandler<CollectArticlesCommand, CollectResult> _handler;
    public CollectWorker(ICommandHandler<CollectArticlesCommand, CollectResult> handler) => _handler = handler;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Simple timer; in production use a scheduler or CRON via external job.
        while (!ct.IsCancellationRequested)
        {
            await _handler.HandleAsync(new CollectArticlesCommand(), ct);
            await Task.Delay(TimeSpan.FromHours(6), ct);
        }
    }
}
```

## 6. Tests
- Unit: Mock readers, repository, and publisher; verify `HandleAsync` processes all sources and publishes messages.
- Integration: Use Testcontainers for PostgreSQL and RabbitMQ; run the worker for a short period and assert database rows and queue messages.

## 7. Verification
1. `dotnet run --project src/NetJournal.Collector` should connect to RabbitMQ and Postgres.
2. After 6 h or manual trigger, check `articles` table for new rows.
3. Consume a message from `collector.ready` queue and validate payload.
4. Run `dotnet test` – all tests pass.

---

**Next**: Implement `ISourceReader` interfaces and concrete readers.
