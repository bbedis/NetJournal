using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Tiingo wrapper (verified free tier: 1000 calls/day, capped 50/hour, 500 unique symbols/
/// month; key = TIINGO_API_KEY). Endpoint shape verified from the provider docs:
/// <c>GET {base}/tiingo/daily/{ticker}/prices?token=...</c> — response is a JSON array of
/// {date, open, high, low, close, volume, adjOpen, ...}, newest first. The first element is
/// the latest daily bar. 429/5xx → <see cref="MarketProviderException"/> with the server
/// delay when present.
/// </summary>
public class TiingoDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    public string ProviderName => "tiingo";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("tiingo: TIINGO_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/tiingo/daily/{Uri.EscapeDataString(symbol)}/prices?token={apiKey}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"tiingo transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"tiingo rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"tiingo HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new MarketProviderException($"tiingo empty/invalid response for {symbol}");

        var bar = doc.RootElement[0];
        if (!bar.TryGetProperty("close", out var close) || close.ValueKind != JsonValueKind.Number)
            throw new MarketProviderException($"tiingo malformed response for {symbol}");
        if (!bar.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException($"tiingo malformed response for {symbol}");

        // Tiingo emits a full ISO timestamp ("2026-12-15T00:00:00.000Z"); take the date part.
        var raw = dateElement.GetString()!;
        var quoteDate = raw.Length >= 10 ? DateOnly.Parse(raw[..10]) : DateOnly.Parse(raw);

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