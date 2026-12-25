using NetJournal.Shared;

namespace NetJournal.Market.Application.Commands;

// One-shot historical load (run mode `backfill`). From is the first date to ask for; the
// handler clamps it to strictly before today so a bad config cannot ask for an empty or
// inverted window. MaxParallelFetches is the same bounded fan-out as collect (decision #7).
// NowUtc is the injectable clock for tests; null = UtcNow.
public record BackfillMarketCommand(
    DateOnly From,
    int MaxParallelFetches = 1,
    DateTime? NowUtc = null) : ICommand<BackfillMarketResult>;

public record BackfillMarketResult(int InstrumentsTotal, int QuotesWritten);