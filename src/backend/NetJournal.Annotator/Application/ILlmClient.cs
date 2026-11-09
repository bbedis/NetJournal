using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Annotator.Application;

public interface ILlmClient
{
    Task<EntityMetadata> ExtractAsync(string content, CancellationToken ct = default);
}
