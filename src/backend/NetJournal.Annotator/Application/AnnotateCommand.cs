using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Annotator.Application;

public record AnnotateCommand(Guid ArticleId) : ICommand<AnnotateResult>;
public record AnnotateResult(Guid ArticleId, EntityMetadata Metadata);
