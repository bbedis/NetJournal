using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Frankfurter wrapper (verified free tier: no quota, no API key). Fetches the latest rate
/// for a quote currency pair (e.g. XAU/USD, XAG/USD) from
/// <c>GET {base}/rate/{base}/{quote}</c> — v2 response shape: {date, base, quote, rate}.
/// A metals "quote" is the rate value; open/high/low/volume are not published by this API
/// and stay null. 429/5xx → <see cref="MarketProviderException"/> with the server delay when
/// present so the handler can persist a cooldown (no in-run wait).
/// </summary>
public class FrankfurterDataProvider(HttpClient httpClient, string baseUrl) : IMarketDataProvider
{
    public string ProviderName => "frankfurter";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        // Frankfurter pair format is {base}/{quote}; the instrument symbol is the quote
        // currency (XAU, XAG, ...). Base is the currency the rate is quoted in.
        var (baseCurrency, quoteCurrency) = symbol.Contains('/')
            ? (symbol.Split('/')[0], symbol.Split('/')[1])
            : ("USD", symbol);

        var url = $"{baseUrl.TrimEnd('/')}/rate/{baseCurrency}/{quoteCurrency}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"frankfurter transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"frankfurter rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"frankfurter HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("rate", out var rate) || rate.ValueKind != JsonValueKind.Number)
            throw new MarketProviderException($"frankfurter malformed response for {symbol}");
        if (!doc.RootElement.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException($"frankfurter malformed response for {symbol}");

        var quoteDate = DateOnly.Parse(dateElement.GetString()!);

        // Frankfurter is an FX reference-rate API: for a metal it returns OUNCES PER USD, not a
        // price. Gold at 0.00027118 XAU/USD is 3687.86 USD/oz. Storing the raw rate would put a
        // sub-unit number in market_quote.close and every article built on it would be wrong, so
        // the metal codes are inverted into a price quoted in the base currency.
        var value = rate.GetDecimal();
        if (Metals.Contains(quoteCurrency))
        {
            if (value == 0m)
                throw new MarketProviderException($"frankfurter zero rate for {symbol}");
            value = Math.Round(1m / value, 6);
            quoteCurrency = baseCurrency;
        }

        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: quoteDate,
            Open: null,
            High: null,
            Low: null,
            Close: value,
            Volume: null,
            Currency: quoteCurrency,
            Provider: ProviderName,
            CollectedAt: DateTime.UtcNow);
    }

    // Codes Frankfurter serves as an FX-style rate rather than a price. Only the metals we
    // actually track are listed; an unknown pair is stored as-is.
    private static readonly HashSet<string> Metals = new(StringComparer.OrdinalIgnoreCase) { "XAU", "XAG" };

    private static TimeSpan? ParseRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null)
            return null;
        if (header.Delta is { } delta)
            return delta;
        if (header.Date is { } date)
        {
            var delay = date - DateTimeOffset.UtcNow;
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }
        return null;
    }
}