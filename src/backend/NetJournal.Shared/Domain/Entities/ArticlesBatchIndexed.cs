namespace NetJournal.Shared.Domain.Entities;

/// <summary>
/// A collector cycle is fully treated: every row of the batch reached a terminal status
/// (indexed, failed or skipped). Published best-effort by the Indexer (last row indexed) and
/// the Annotator (last row failed/skipped) via the shared BatchCompletion helper.
/// <paramref name="TotalCount"/> counts every treated row of the batch — the number the app
/// shows the user ("N new articles"), failed and skipped included.
/// </summary>
public record ArticlesBatchIndexed(Guid BatchId, int TotalCount);