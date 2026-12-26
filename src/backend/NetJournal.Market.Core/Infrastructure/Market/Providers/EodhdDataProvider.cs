using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// EODHD wrapper (verified free tier: 20 calls/day, 20/min; key = EODHD_API_KEY). Endpoint
/// verified from the provider docs page: <c>GET {base}/{SYMBOL}?api_token=...&amp;fmt=json&amp;period=d&amp;order=d</c>
/// — response is a JSON array of {date, open, high, low, close, adjusted_close, volume},
/// newest-first when order=d. Takes the LAST (most recent) element as the daily quote.
/// 429/5xx → <see cref="MarketProviderException"/> with the server delay when present.
/// </summary>
public class EodhdDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    public string ProviderName => "eodhd";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("eodhd: EODHD_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/{symbol}?api_token={apiKey}&fmt=json&period=d&order=d";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"eodhd transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"eodhd rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"eodhd HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new MarketProviderException($"eodhd empty/invalid response for {symbol}");

        // order=d → newest first; the first element is the latest daily bar.
        var bar = doc.RootElement[0];
        if (!bar.TryGetProperty("close", out var close) || close.ValueKind != JsonValueKind.Number)
            throw new MarketProviderException($"eodhd malformed response for {symbol}");
        if (!bar.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException($"eodhd malformed response for {symbol}");

        var quoteDate = DateOnly.Parse(dateElement.GetString()!);

        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: quoteDate,
            Open: GetNullableDecimal(bar, "open"),
            High: GetNullableDecimal(bar, "high"),
            Low: GetNullableDecimal(bar, "low"),
            Close: close.GetDecimal(),
            Volume: bar.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Number
                ? volume.GetInt64()
                : null,
            Currency: null,
            Provider: ProviderName,
            CollectedAt: DateTime.UtcNow);
    }

    /// <summary>
    /// History endpoint verified live 2026-12-25: the same EOD call with <c>&amp;from=&amp;to=</c>
    /// (yyyy-MM-dd) returns the whole window as the same {date, open, high, low, close, volume}
    /// array, newest-first. Free tier bills every call, so the backfill counts it like any
    /// other attempt.
    /// </summary>
    public async Task<IEnumerable<MarketQuote>> GetHistoryAsync(
        Guid instrumentId, string symbol, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("eodhd: EODHD_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/{symbol}?api_token={apiKey}&fmt=json&period=d" +
                  $"&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&order=d";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"eodhd transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"eodhd rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"eodhd HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        // An empty window (weekends only, delisted symbol) is a legal answer, not a failure.
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return [];

        var quotes = new List<MarketQuote>();
        foreach (var bar in doc.RootElement.EnumerateArray())
        {
            if (!bar.TryGetProperty("close", out var close) || close.ValueKind != JsonValueKind.Number)
                continue;
            if (!bar.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
                continue;

            quotes.Add(new MarketQuote(
                Id: Guid.NewGuid(),
                InstrumentId: instrumentId,
                QuoteDate: DateOnly.Parse(dateElement.GetString()!),
                Open: GetNullableDecimal(bar, "open"),
                High: GetNullableDecimal(bar, "high"),
                Low: GetNullableDecimal(bar, "low"),
                Close: close.GetDecimal(),
                Volume: bar.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Number
                    ? volume.GetInt64()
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