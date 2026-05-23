# Sprint 2 – Annotator Service

## Goal
Consume `collector.ready` messages, call Ollama, extract entities, update PostgreSQL, and publish `annotator.done`.

## 1. Architecture
- **Application:** `AnnotateCommand`, `AnnotateHandler`.
- **Infrastructure:** `OllamaClient`, `PostgreSqlRepository`, `RabbitMqPublisher`.
- **LLM Prompt:** JSON schema defined in `NETJOURNAL_TECH_GUIDE.md`.

## 2. Annotator Example
````csharp
// Application/Commands/AnnotateCommand.cs
public record AnnotateCommand(Guid ArticleId) : ICommand<AnnotateResult>;
public record AnnotateResult(Guid ArticleId, EntityMetadata Metadata);

// Handlers/AnnotateHandler.cs
public class AnnotateHandler : ICommandHandler<AnnotateCommand, AnnotateResult>
{
    private readonly IArticleRepository _repo;
    private readonly IOllamaClient _llm;
    private readonly IRabbitMqPublisher _publisher;

    public async Task<AnnotateResult> HandleAsync(AnnotateCommand cmd, CancellationToken ct)
    {
        var article = await _repo.GetAsync(cmd.ArticleId);
        var json = await _llm.ExtractAsync(article.Content);
        var metadata = JsonSerializer.Deserialize<EntityMetadata>(json);
        article.Metadata = metadata;
        article.Status = "annotated";
        await _repo.UpdateAsync(article);
        await _publisher.PublishAsync("annotator.done", article);
        return new AnnotateResult(article.Id, metadata);
    }
}
````

## 3. LLM Integration
- Use the OpenAI SDK compatible with Ollama (`OpenAI` package).
- Endpoint: `http://ollama:11434/api/generate`.
- Prompt: as defined in `NETJOURNAL_TECH_GUIDE.md`.

## 4. Message Schema
````json
{
  "articleId": "guid",
  "metadata": { "companies": [...], "persons": [...], "countries": [...], "cities": [...], "events": [...], "event_date": "YYYY-MM-DD", "tags": [...] }
}
````

## 5. Testing
- Unit test `AnnotateHandler` with mock `IOllamaClient`.
- Integration test with Testcontainers.

---

**Verification:**
- Publish a `collector.ready` message.
- Verify `annotator.done` contains metadata.
- Confirm PostgreSQL row status updated.
