namespace NetJournal.Market.Domain.Abstractions;

/// <summary>
/// Resolves the provider wrapper for a registry name ("frankfurter", "eodhd", ...). Same
/// shape as the Collector's SourceReaderFactory; tests substitute this to keep the collect
/// handler free of any live HTTP.
/// </summary>
public interface IMarketDataProviderFactory
{
    IMarketDataProvider Create(string providerName);
}