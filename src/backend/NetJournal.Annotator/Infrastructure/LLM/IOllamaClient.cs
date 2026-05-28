using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Annotator.Infrastructure.LLM;

public interface IOllamaClient
{
    Task<EntityMetadata> ExtractAsync(string content, CancellationToken ct = default);
}
