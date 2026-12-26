using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Twelve Data wrapper (verified free tier: 8 credits/min, 800/day; key = TWELVEDATA_API_KEY).
/// Endpoint shape verified by live probe of the demo key:
/// <c>GET {base}/time_series?symbol=...&amp;interval=1day&amp;apikey=...</c> — response
/// {meta:{...}, values:[{datetime, open, high, low, close, volume}]} (numeric strings),
/// newest first. The first value is the latest daily bar. No commodities on the free tier.
/// 429/5xx → <see cref="MarketProviderException"/> with the server delay when present.
/// </summary>
public class TwelveDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    public string ProviderName => "twelvedata";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("twelvedata: TWELVEDATA_API_KEY is not configured");

        var url = $"{baseUrl.TrimEnd('/')}/time_series?symbol={Uri.EscapeDataString(symbol)}&interval=1day&apikey={apiKey}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"twelvedata transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"twelvedata rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"twelvedata HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() == 0)
            throw new MarketProviderException($"twelvedata empty/invalid response for {symbol}");

        var bar = values[0];
        if (!bar.TryGetProperty("close", out var close)
            || (close.ValueKind != JsonValueKind.Number && close.ValueKind != JsonValueKind.String))
            throw new MarketProviderException($"twelvedata malformed response for {symbol}");
        if (!bar.TryGetProperty("datetime", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException($"twelvedata malformed response for {symbol}");

        // "2026-12-15" date-only (1day interval); tolerate an ISO timestamp too.
        var raw = dateElement.GetString()!;
        var quoteDate = raw.Length >= 10 ? DateOnly.Parse(raw[..10]) : DateOnly.Parse(raw);

        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: quoteDate,
            Open: GetNullableDecimal(bar, "open"),
            High: GetNullableDecimal(bar, "high"),
            Low: GetNullableDecimal(bar, "low"),
            Close: close.ValueKind == JsonValueKind.String
                ? decimal.Parse(close.GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                : close.GetDecimal(),
            Volume: bar.TryGetProperty("volume", out var volume) && (volume.ValueKind == JsonValueKind.Number || volume.ValueKind == JsonValueKind.String)
                ? (volume.ValueKind == JsonValueKind.String
                    ? long.Parse(volume.GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                    : volume.GetInt64())
                : null,
            Currency: doc.RootElement.TryGetProperty("meta", out var meta) && meta.TryGetProperty("currency", out var currency) && currency.ValueKind == JsonValueKind.String
                ? currency.GetString()
                : null,
            Provider: ProviderName,
            CollectedAt: DateTime.UtcNow);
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