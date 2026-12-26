using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Marketstack wrapper (verified free tier: 100 requests/month "free forever"; key =
/// MARKETSTACK_API_KEY). Endpoint shape verified from the provider docs:
/// <c>GET {base}/v1/eod?access_key=...&amp;symbols=...</c> — response
/// {pagination:{...}, data:[{date, open, high, low, close, volume, symbol, exchange}]}.
/// Free tier covers EOD stocks only. 429/5xx → <see cref="MarketProviderException"/>.
/// </summary>
public class MarketstackDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    public string ProviderName => "marketstack";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("marketstack: MARKETSTACK_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/v1/eod?access_key={apiKey}&symbols={Uri.EscapeDataString(symbol)}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"marketstack transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"marketstack rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"marketstack HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
            throw new MarketProviderException($"marketstack empty/invalid response for {symbol}");

        var bar = data[0];
        if (!bar.TryGetProperty("close", out var close) || close.ValueKind != JsonValueKind.Number)
            throw new MarketProviderException($"marketstack malformed response for {symbol}");
        if (!bar.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException($"marketstack malformed response for {symbol}");

        // "2021-04-09T00:00:00+0000" ISO-8601; take the date part.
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