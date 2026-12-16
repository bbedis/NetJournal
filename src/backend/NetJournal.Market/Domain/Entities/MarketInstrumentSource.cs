namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// One link of an instrument's ordered fetch chain (market_instrument_source). Position 0 is
/// the provider named in <c>market_instrument.provider_id</c>; later positions are tried in
/// order when the previous link fails, is rate-limited, or has no quota left.
///
/// <see cref="ProviderSymbol"/> is stored per row rather than derived because the same
/// instrument is not spelled the same way everywhere — EODHD wants GSPC.INDX where Yahoo and
/// FMP want ^GSPC. An instrument with no rows here is fetched from its single provider_id.
/// </summary>
public record MarketInstrumentSource(
    Guid Id,
    Guid InstrumentId,
    Guid ProviderId,
    string ProviderSymbol,
    int Position);