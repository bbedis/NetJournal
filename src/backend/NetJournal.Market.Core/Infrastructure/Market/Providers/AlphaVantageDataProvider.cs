using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Alpha Vantage wrapper (verified free tier: 25 requests/day; key = ALPHAVANTAGE_API_KEY).
/// Endpoint shape verified from the provider docs page:
/// <c>GET {base}/query?function=TIME_SERIES_DAILY&amp;symbol=...&amp;apikey=...</c> —
/// response {Meta Data:{...}, "Time Series (Daily)":{"YYYY-MM-DD":{"1. open","2. high",
/// "3. low","4. close","5. volume"}}}, newest date first. The first dated entry is the
/// latest daily bar. The demo key only answers a handful of symbols — that is a provider
/// limit, not a defect. 429/5xx → <see cref="MarketProviderException"/>.
/// </summary>
public class AlphaVantageDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    public string ProviderName => "alphavantage";

    private const string SeriesKey = "Time Series (Daily)";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("alphavantage: ALPHAVANTAGE_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/query?function=TIME_SERIES_DAILY&symbol={Uri.EscapeDataString(symbol)}&apikey={apiKey}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"alphavantage transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"alphavantage rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"alphavantage HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        // The demo key answers {"Information": "..."} instead of data — surface it as a clear
        // quota/configuration failure rather than a malformed response.
        if (doc.RootElement.TryGetProperty("Information", out var info) && info.ValueKind == JsonValueKind.String)
            throw new MarketProviderException($"alphavantage: {info.GetString()}");

        if (doc.RootElement.TryGetProperty("Note", out var note) && note.ValueKind == JsonValueKind.String)
            throw new MarketProviderException($"alphavantage: {note.GetString()}");

        if (!doc.RootElement.TryGetProperty(SeriesKey, out var series) || series.ValueKind != JsonValueKind.Object)
            throw new MarketProviderException($"alphavantage empty/invalid response for {symbol}");

        // Newest date first; properties are enumerated in insertion order (descending dates).
        // AV emits the OHLCV fields as JSON strings ("4. close":"101.0000"), so every numeric
        // field is parsed invariant from either a number or a string.
        foreach (var entry in series.EnumerateObject())
        {
            var bar = entry.Value;
            if (!bar.TryGetProperty("4. close", out var close)
                || (close.ValueKind != JsonValueKind.Number && close.ValueKind != JsonValueKind.String))
                continue;
            if (close.ValueKind == JsonValueKind.String
                && !decimal.TryParse(close.GetString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _))
                continue;

            var quoteDate = DateOnly.Parse(entry.Name);

            return new MarketQuote(
                Id: Guid.NewGuid(),
                InstrumentId: instrumentId,
                QuoteDate: quoteDate,
                Open: GetNullableDecimal(bar, "1. open"),
                High: GetNullableDecimal(bar, "2. high"),
                Low: GetNullableDecimal(bar, "3. low"),
                Close: close.ValueKind == JsonValueKind.String
                    ? decimal.Parse(close.GetString()!, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture)
                    : close.GetDecimal(),
                Volume: GetNullableInt64(bar, "5. volume"),
                Currency: null,
                Provider: ProviderName,
                CollectedAt: DateTime.UtcNow);
        }

        throw new MarketProviderException($"alphavantage no usable daily bar for {symbol}");
    }

    private static decimal? GetNullableDecimal(JsonElement bar, string name)
    {
        if (!bar.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDecimal(),
            JsonValueKind.String when decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

    private static long? GetNullableInt64(JsonElement bar, string name)
    {
        if (!bar.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetInt64(),
            JsonValueKind.String when long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        };
    }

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