# Sprint 1 – Collector Service

## Goal
Collect 2000 articles per cycle, deduplicate, store in PostgreSQL, and publish to RabbitMQ.

## 1. Architecture
- **Domain:** `Article` entity, `SourceConfig` value object.
- **Application:** `CollectArticlesCommand`, `CollectArticlesHandler`.
- **Infrastructure:** `RssReader`, `ApiReader`, `Scraper`, `PostgreSqlRepository`, `RabbitMqPublisher`.
- **Dispatcher:** used to send command.

## 2. Collector Example
````csharp
// Application/Commands/CollectArticlesCommand.cs
public record CollectArticlesCommand(int MaxArticles = 2000) : ICommand<CollectResult>;
public record CollectResult(int Retrieved, int New);

// Handlers/CollectArticlesHandler.cs
public class CollectArticlesHandler : ICommandHandler<CollectArticlesCommand, CollectResult>
{
    private readonly IEnumerable<ISourceReader> _readers;
    private readonly IArticleRepository _repo;
    private readonly IRabbitMqPublisher _publisher;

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
            await _publisher.PublishAsync("collector.ready", a);
        return new CollectResult(all.Count, newArticles.Count);
    }
}
````

## 3. Deduplication
- Use `url_hash` (SHA256) column with unique index.
- `InsertUniqueAsync` performs a bulk upsert with `ON CONFLICT (url_hash) DO NOTHING`.

## 4. Message Schema
````json
{
  "articleId": "guid",
  "title": "...",
  "content": "...",
  "url": "..."
}
````

## 5. Testing
- Unit tests for handler with mock readers.
- Integration test with Testcontainers PostgreSQL and RabbitMQ.

---

**Verification:**
- Run `dotnet test` for Collector.
- Ensure new articles are inserted and messages published.
