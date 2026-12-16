using NetJournal.Shared;

namespace NetJournal.Market.Application.Commands;

// MaxParallelFetches is the bounded fan-out degree (decision #7, dev default 1, prod
// env-overridable): at most this many provider tasks run concurrently, each walking its own
// instruments with per-minute pacing inside the task. Travels in the command so handlers are
// unit-testable without IConfiguration.
public record CollectMarketCommand(int MaxParallelFetches = 1) : ICommand<CollectMarketResult>;

public record CollectMarketResult(int InstrumentsTotal, int QuotesWritten);