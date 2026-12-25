using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Yahoo Finance wrapper. UNOFFICIAL: no published quota, no SLA, and Yahoo's terms restrict
/// commercial use — which is why nothing in the universe depends on this provider alone and it
/// is seeded as a fallback as well as a primary.
///
/// Endpoint verified live on 2026-12-16 against all 27 instruments:
/// <c>GET {base}/v8/finance/chart/{SYMBOL}?range=5d&amp;interval=1d</c>. The response carries
/// <c>chart.result[0].timestamp[]</c> and <c>chart.result[0].indicators.quote[0].close[]</c>;
/// the newest bar with a non-null close is taken as the daily quote. open/high/low/volume are
/// read from the same bar where present.
///
/// Yahoo occasionally answers 429 with no Retry-After, so a 429 here surfaces as a plain
/// <see cref="MarketProviderException"/> and the handler moves to the next source in the chain.
/// </summary>
public class YahooDataProvider(HttpClient httpClient, string baseUrl) : IMarketDataProvider
{
    public string ProviderName => "yahoo";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        var url = $"{baseUrl.TrimEnd('/')}/v8/finance/chart/{Uri.EscapeDataString(symbol)}?range=5d&interval=1d";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"yahoo transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"yahoo rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"yahoo HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var root = doc.RootElement;
        if (!root.TryGetProperty("chart", out var chart))
            throw new MarketProviderException($"yahoo malformed response for {symbol}");

        if (chart.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw new MarketProviderException($"yahoo error for {symbol}: {error.GetRawText()}");

        if (!chart.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array || result.GetArrayLength() == 0)
            throw new MarketProviderException($"yahoo no result for {symbol}");

        var series = result[0];
        if (!series.TryGetProperty("timestamp", out var timestamps) || timestamps.ValueKind != JsonValueKind.Array)
            throw new MarketProviderException($"yahoo no timestamps for {symbol}");

        // Shape: chart.result[0].indicators is an OBJECT whose "quote" is the array of bar
        // sets; quote[0].close is the array of closes, aligned with timestamp[].
        if (!series.TryGetProperty("indicators", out var indicators)
            || indicators.ValueKind != JsonValueKind.Object
            || !indicators.TryGetProperty("quote", out var quoteArr)
            || quoteArr.ValueKind != JsonValueKind.Array
            || quoteArr.GetArrayLength() == 0
            || !quoteArr[0].TryGetProperty("close", out var closes)
            || closes.ValueKind != JsonValueKind.Array)
            throw new MarketProviderException($"yahoo no closing prices for {symbol}");

        // Walk the bars newest-first and take the last one that actually closed.
        decimal? close = null;
        DateTimeOffset date = default;
        for (var i = timestamps.GetArrayLength() - 1; i >= 0; i--)
        {
            if (i >= closes.GetArrayLength() || closes[i].ValueKind != JsonValueKind.Number)
                continue;

            close = closes[i].GetDecimal();
            date = DateTimeOffset.FromUnixTimeSeconds(timestamps[i].GetInt64());
            break;
        }

        if (close is not { } value)
            throw new MarketProviderException($"yahoo no closing price for {symbol}");

        var currency = series.TryGetProperty("meta", out var meta) && meta.TryGetProperty("currency", out var cur)
            && cur.ValueKind == JsonValueKind.String
            ? cur.GetString()
            : null;

        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: DateOnly.FromDateTime(date.DateTime),
            Open: null,
            High: null,
            Low: null,
            Close: value,
            Volume: null,
            Currency: currency,
            Provider: ProviderName,
            CollectedAt: DateTime.UtcNow);
    }

    /// <summary>
    /// History via the same chart endpoint with <c>period1/period2</c> (epoch seconds) instead
    /// of <c>range=5d</c> — verified live 2026-12-25. The parallel arrays (timestamp[],
    /// indicators.quote[0].{open,high,low,close,volume}[]) are walked bar by bar; bars with a
    /// null close (holidays, half-days) are skipped, and an empty window is a legal answer.
    /// UNOFFICIAL provider: same no-SLA caveats as the daily path.
    /// </summary>
    public async Task<IEnumerable<MarketQuote>> GetHistoryAsync(
        Guid instrumentId, string symbol, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var period1 = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        // period2 is exclusive-ish at day grain: ask one day past `to` so the last day lands.
        var period2 = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();

        var url = $"{baseUrl.TrimEnd('/')}/v8/finance/chart/{Uri.EscapeDataString(symbol)}" +
                  $"?period1={period1}&period2={period2}&interval=1d";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"yahoo transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"yahoo rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"yahoo HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var root = doc.RootElement;
        if (!root.TryGetProperty("chart", out var chart)
            || !chart.TryGetProperty("result", out var result)
            || result.ValueKind != JsonValueKind.Array
            || result.GetArrayLength() == 0)
            return [];

        var series = result[0];
        if (!series.TryGetProperty("timestamp", out var timestamps) || timestamps.ValueKind != JsonValueKind.Array)
            return [];

        if (!series.TryGetProperty("indicators", out var indicators)
            || indicators.ValueKind != JsonValueKind.Object
            || !indicators.TryGetProperty("quote", out var quoteArr)
            || quoteArr.ValueKind != JsonValueKind.Array
            || quoteArr.GetArrayLength() == 0)
            return [];

        var quote = quoteArr[0];
        if (!quote.TryGetProperty("close", out var closes) || closes.ValueKind != JsonValueKind.Array)
            return [];

        var quotes = new List<MarketQuote>();
        for (var i = 0; i < timestamps.GetArrayLength(); i++)
        {
            if (i >= closes.GetArrayLength() || closes[i].ValueKind != JsonValueKind.Number)
                continue;

            quotes.Add(new MarketQuote(
                Id: Guid.NewGuid(),
                InstrumentId: instrumentId,
                QuoteDate: DateOnly.FromDateTime(
                    DateTimeOffset.FromUnixTimeSeconds(timestamps[i].GetInt64()).UtcDateTime),
                Open: ReadDecimalAt(quote, "open", i),
                High: ReadDecimalAt(quote, "high", i),
                Low: ReadDecimalAt(quote, "low", i),
                Close: closes[i].GetDecimal(),
                Volume: ReadInt64At(quote, "volume", i),
                Currency: null,
                Provider: ProviderName,
                CollectedAt: DateTime.UtcNow));
        }

        quotes.Sort((a, b) => a.QuoteDate.CompareTo(b.QuoteDate));
        return quotes;
    }

    private static decimal? ReadDecimalAt(JsonElement bar, string name, int index)
        => bar.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            && index < arr.GetArrayLength() && arr[index].ValueKind == JsonValueKind.Number
            ? arr[index].GetDecimal()
            : null;

    private static long? ReadInt64At(JsonElement bar, string name, int index)
        => bar.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array
            && index < arr.GetArrayLength() && arr[index].ValueKind == JsonValueKind.Number
            ? (long)arr[index].GetDouble()
            : null;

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