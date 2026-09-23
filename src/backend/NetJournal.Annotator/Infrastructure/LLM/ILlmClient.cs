using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Annotator.Infrastructure.LLM;

public interface ILlmClient
{
    Task<EntityMetadata> ExtractAsync(string content, CancellationToken ct = default);
}
