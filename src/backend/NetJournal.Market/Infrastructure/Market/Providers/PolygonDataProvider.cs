using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Polygon.io wrapper — the company renamed itself Massive on 2025-10-30; api.polygon.io still
/// answers (verified live 2026-12-25), so the seeded base URL stays. Verified free tier
/// ("Stocks Basic"): 5 calls/min, no published daily cap, 2 years of US end-of-day history.
/// Key = POLYGON_API_KEY.
///
/// Endpoint verified live 2026-12-25:
/// <c>GET {base}/v2/aggs/ticker/{SYMBOL}/range/1/day/{from}/{to}?apiKey=...&amp;adjusted=true</c>
/// — response is {ticker, queryCount, resultsCount, adjusted, results[]}, each bar
/// {t (epoch ms), o, h, l, c, v, n, vw}. One call serves a whole date range, which is what
/// makes the backfill cheap. Empty results are legal (no trading days in the window); a
/// missing key, 429 or 5xx throws <see cref="MarketProviderException"/> like every wrapper.
/// </summary>
public class PolygonDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    // The daily-quote path reuses the history endpoint over a short recent window and takes
    // the last bar — the provider's own "prev" endpoint was not verified, so nothing depends
    // on an unverified shape.
    private static readonly int DailyWindowDays = 10;

    public string ProviderName => "polygon";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddDays(-DailyWindowDays);
        var bars = await FetchBarsAsync(instrumentId, symbol, from, to, ct).ConfigureAwait(false);

        if (bars.Count == 0)
            throw new MarketProviderException($"polygon no closing price for {symbol}");

        return bars[bars.Count - 1];
    }

    public async Task<IEnumerable<MarketQuote>> GetHistoryAsync(
        Guid instrumentId, string symbol, DateOnly from, DateOnly to, CancellationToken ct = default)
        => await FetchBarsAsync(instrumentId, symbol, from, to, ct).ConfigureAwait(false);

    private async Task<List<MarketQuote>> FetchBarsAsync(
        Guid instrumentId, string symbol, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("polygon: POLYGON_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/v2/aggs/ticker/{Uri.EscapeDataString(symbol)}" +
                  $"/range/1/day/{from:yyyy-MM-dd}/{to:yyyy-MM-dd}?apiKey={apiKey}&adjusted=true";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"polygon transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"polygon rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"polygon HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var quotes = new List<MarketQuote>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("results", out var results)
            || results.ValueKind != JsonValueKind.Array)
            return quotes; // no results key at all: treat as an empty window, not a failure

        foreach (var bar in results.EnumerateArray())
        {
            if (!bar.TryGetProperty("t", out var epoch) || epoch.ValueKind != JsonValueKind.Number)
                continue;
            if (!bar.TryGetProperty("c", out var close) || close.ValueKind != JsonValueKind.Number)
                continue;

            quotes.Add(new MarketQuote(
                Id: Guid.NewGuid(),
                InstrumentId: instrumentId,
                QuoteDate: DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(epoch.GetInt64()).UtcDateTime),
                Open: GetNullableDecimal(bar, "o"),
                High: GetNullableDecimal(bar, "h"),
                Low: GetNullableDecimal(bar, "l"),
                Close: close.GetDecimal(),
                Volume: bar.TryGetProperty("v", out var volume) && volume.ValueKind == JsonValueKind.Number
                    ? (long)volume.GetDouble()
                    : null,
                Currency: null,
                Provider: ProviderName,
                CollectedAt: DateTime.UtcNow));
        }

        quotes.Sort((a, b) => a.QuoteDate.CompareTo(b.QuoteDate));
        return quotes;
    }

    private static decimal? GetNullableDecimal(JsonElement bar, string name)
        => bar.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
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