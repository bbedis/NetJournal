using NetJournal.Shared;

namespace NetJournal.Market.Application.Commands;

// MaxParallelFetches is the bounded fan-out degree (decision #7, dev default 1, prod
// env-overridable): at most this many provider tasks run concurrently, each walking its own
// instruments with per-minute pacing inside the task. Travels in the command so handlers are
// unit-testable without IConfiguration.
//
// EodPublishLagMinutes: buffer after an exchange close before the provider is assumed to have
// published the final EOD value (config Market:EodPublishLagMinutes; 15 is an assumption, not
// a measured provider latency — tunable). NowUtc is the injectable clock for tests; null = UtcNow.
public record CollectMarketCommand(
    int MaxParallelFetches = 1,
    int EodPublishLagMinutes = 15,
    DateTime? NowUtc = null) : ICommand<CollectMarketResult>;

public record CollectMarketResult(int InstrumentsTotal, int QuotesWritten);