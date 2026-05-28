using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Shared.Domain.Entities;

public record AnnotatorDoneMessage(Guid ArticleId, EntityMetadata Metadata);
