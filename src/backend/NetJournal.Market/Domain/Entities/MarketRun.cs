namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// Collection-run bookkeeping row (market_collection_run): cron observability — status,
/// counts, and the errors JSONB array (also the source for failed-attempt quota counting).
/// </summary>
public record MarketRun(
    Guid Id,
    string RunMode,
    DateTime StartedAt,
    DateTime? FinishedAt,
    string Status,
    int InstrumentsTotal,
    int QuotesWritten,
    string Errors);