using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Infrastructure.Market.Providers;

namespace NetJournal.Market.Infrastructure.Market;

/// <summary>
/// Resolves the provider wrapper for a registry name ("frankfurter", "eodhd", ...). Keys come
/// from the environment/config by the name stored in market_provider.auth_header (the NAME,
/// never the value). Unknown names throw so a mis-seeded row fails loudly, not silently.
/// </summary>
public class MarketDataProviderFactory(IConfiguration config) : IMarketDataProviderFactory
{
    public IMarketDataProvider Create(string providerName)
    {
        switch (providerName.ToLowerInvariant())
        {
            case "frankfurter":
                return new FrankfurterDataProvider(
                    MarketHttp.Create("https://api.frankfurter.dev/v2"),
                    "https://api.frankfurter.dev/v2");

            case "eodhd":
                return new EodhdDataProvider(
                    MarketHttp.Create("https://eodhd.com/api/eod"),
                    "https://eodhd.com/api/eod",
                    ResolveKey("EODHD_API_KEY"));

            case "twelvedata":
                return new TwelveDataProvider(
                    MarketHttp.Create("https://api.twelvedata.com"),
                    "https://api.twelvedata.com",
                    ResolveKey("TWELVEDATA_API_KEY"));

            case "alphavantage":
                return new AlphaVantageDataProvider(
                    MarketHttp.Create("https://www.alphavantage.co"),
                    "https://www.alphavantage.co",
                    ResolveKey("ALPHAVANTAGE_API_KEY"));

            case "tiingo":
                return new TiingoDataProvider(
                    MarketHttp.Create("https://api.tiingo.com"),
                    "https://api.tiingo.com",
                    ResolveKey("TIINGO_API_KEY"));

            case "marketstack":
                return new MarketstackDataProvider(
                    MarketHttp.Create("https://api.marketstack.com"),
                    "https://api.marketstack.com",
                    ResolveKey("MARKETSTACK_API_KEY"));

            // UNOFFICIAL, no key, no published quota — a fallback, never the only path.
            case "yahoo":
                return new YahooDataProvider(
                    MarketHttp.Create("https://query1.finance.yahoo.com"),
                    "https://query1.finance.yahoo.com");

            case "fmp":
                return new FmpDataProvider(
                    MarketHttp.Create("https://financialmodelingprep.com"),
                    "https://financialmodelingprep.com",
                    ResolveKey("FMP_API_KEY"));

            // Polygon.io, renamed Massive 2025-10-30; api.polygon.io still answers (verified
            // live 2026-12-25). Free Stocks Basic: 5 calls/min, 2 years of US EOD history.
            case "polygon":
                return new PolygonDataProvider(
                    MarketHttp.Create("https://api.polygon.io"),
                    "https://api.polygon.io",
                    ResolveKey("POLYGON_API_KEY"));

            // Alpaca Markets (Market Data API). Auth is a key+secret PAIR carried as HEADERS, not a
            // query param — see AlpacaDataProvider. Both env vars must be present or the provider
            // throws at call time naming them.
            case "alpaca":
                return new AlpacaDataProvider(
                    MarketHttp.Create("https://data.alpaca.markets"),
                    "https://data.alpaca.markets",
                    ResolveKey("ALPACA_API_KEY_ID"),
                    ResolveKey("ALPACA_API_SECRET"));

            // Sparcero MiFID II (EU/UK delayed prices, 50k/day free). Symbol format MIC:ISIN —
            // see SparceroDataProvider. Key = SPARCERO_API_KEY; attribution required on display.
            case "sparcero":
                return new SparceroDataProvider(
                    MarketHttp.Create("https://mifid.sparcero.com/api/1.0"),
                    "https://mifid.sparcero.com/api/1.0",
                    ResolveKey("SPARCERO_API_KEY"));

            default:
                throw new ArgumentException($"Unknown market provider: {providerName}", nameof(providerName));
        }
    }

    private string ResolveKey(string envVarName)
        => config[envVarName] ?? string.Empty;
}