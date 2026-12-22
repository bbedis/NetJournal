namespace NetJournal.Shared.Infrastructure.Repositories;

/// <summary>
/// Counts the HTTP attempts a provider has cost us, per GMT day.
///
/// This replaces deriving usage from <c>market_quote.collected_at</c>: a quote is only written
/// on success, so a run whose calls all 404 or 429 looked like a free day and the quota gate
/// never closed. EODHD's own docs state that 404 responses are billed, so the attempt — not
/// the quote — is the unit that matters.
///
/// Shared with the Collector: both services increment the same counter, so a provider used by
/// both is spent from a single daily allowance.
/// </summary>
public interface IMarketProviderUsageRepository
{
    /// <summary>
    /// Attempts recorded for <paramref name="providerId"/> between <paramref name="from"/> and
    /// <paramref name="to"/> inclusive — the same call serves the daily and monthly quota gates.
    /// </summary>
    Task<int> CountCallsAsync(Guid providerId, DateOnly from, DateOnly to, CancellationToken ct = default);

    /// <summary>
    /// Records one attempt. Callers must call this BEFORE issuing the request, so a call that
    /// later fails is still counted against the provider's allowance.
    /// </summary>
    Task RecordCallAsync(Guid providerId, DateOnly day, CancellationToken ct = default);
}