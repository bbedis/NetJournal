using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Financial Modeling Prep wrapper. Free tier verified live on 2026-12-16: 250 credits/day,
/// covering indices and US equities; commodities and non-US equities are premium.
///
/// The old <c>/api/v3/quote</c> endpoint is retired — it answers
/// "Legacy Endpoint : Due to Legacy endpoints being no longer supported". The live one is
/// <c>GET {base}/stable/historical-price-eod/light?symbol=&amp;from=&amp;to=&amp;apikey=</c>,
/// which returns a JSON array of {symbol, date, price, volume}, newest first. The first element
/// is the latest daily bar; it carries no currency, so that stays null.
///
/// 429/5xx → <see cref="MarketProviderException"/> with the server delay when present.
/// </summary>
public class FmpDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    // How far back to ask for. The endpoint wants a window, not a single day.
    private const int WindowDays = 10;

    public string ProviderName => "fmp";

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("fmp: FMP_API_KEY is not configured");

        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddDays(-WindowDays);
        var url = $"{baseUrl.TrimEnd('/')}/stable/historical-price-eod/light"
            + $"?symbol={Uri.EscapeDataString(symbol)}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&apikey={apiKey}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"fmp transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"fmp rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"fmp HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
            throw new MarketProviderException($"fmp empty/invalid response for {symbol}");

        var bar = doc.RootElement[0];
        if (!bar.TryGetProperty("price", out var price) || price.ValueKind != JsonValueKind.Number)
            throw new MarketProviderException($"fmp malformed response for {symbol}");
        if (!bar.TryGetProperty("date", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException($"fmp malformed response for {symbol}");

        var quoteDate = DateOnly.Parse(dateElement.GetString()!);

        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: quoteDate,
            Open: null,
            High: null,
            Low: null,
            Close: price.GetDecimal(),
            Volume: bar.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Number
                ? volume.GetInt64()
                : null,
            Currency: null,
            Provider: ProviderName,
            CollectedAt: DateTime.UtcNow);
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