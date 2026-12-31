using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Sparcero MiFID II wrapper (verified live 2026-12-28 with the user's key: 50,000 requests/day,
/// ~15-minute delayed EU/UK prices; key = SPARCERO_API_KEY). Symbol format is "MIC:ISIN"
/// (e.g. "XPAR:FR0000131104") because Sparcero identifies instruments by ISIN + operating MIC,
/// not by ticker. Endpoint shape verified by live probe:
/// <c>GET {base}/cgi/eod/?isin=...&amp;operatingVenue=...&amp;from=...&amp;to=...</c> — response
/// {"EUR":{"2026-12-28":{"o":..,"h":..,"l":..,"c":..,"v":..,"incomplete":true?}}}. The current
/// session's bar carries "incomplete": true and is SKIPPED on the quote path (a 15-min delay
/// means the bar can still be an intraday print minutes after the gate opens); history keeps
/// every bar as returned. Coverage is equities only — no indices, no Switzerland. History
/// starts around Sept 2025. Attribution "Market data by Sparcero" is required wherever this
/// data is displayed. 429/5xx → <see cref="MarketProviderException"/> with the server delay.
/// </summary>
public class SparceroDataProvider(HttpClient httpClient, string baseUrl, string apiKey) : IMarketDataProvider
{
    public string ProviderName => "sparcero";

    // The current session's bar stays "incomplete" for a while after the gate opens (15-min
    // delay); asking a few days back finds the last COMPLETED bar instead.
    private const int QuoteLookbackDays = 7;

    // A single ISIN can carry price lines in several currencies (verified live: XLON equities
    // also appear under EUR/SEK/HKD/USD roots). Only the venue's home currency is the canonical
    // price line; the others are the same instrument quoted elsewhere and must not be merged
    // into the home series. Backfill merges by date only, so a foreign root on the same date
    // would otherwise win or lose arbitrarily, mixing currencies and units 100× apart.
    // shortcut: a MIC not listed here keeps no line at all (empty history, the chain falls
    // through to the next provider) — add the venue when a new exchange appears.
    private static readonly Dictionary<string, string> VenueHomeCurrency = new(StringComparer.OrdinalIgnoreCase)
    {
        ["XLON"] = "GBP",
        ["XPAR"] = "EUR",
        ["XETR"] = "EUR",
        ["XMIL"] = "EUR",
        ["BMEX"] = "EUR",
        ["XAMS"] = "EUR",
        ["XCSE"] = "DKK",
    };

    /// <summary>One daily bar, materialized before the JsonDocument is disposed.</summary>
    private sealed record SparceroBar(
        decimal Open, decimal High, decimal Low, decimal Close, long? Volume, bool Incomplete);

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("sparcero: SPARCERO_API_KEY is not configured");

        var (mic, isin) = SplitSymbol(symbol);
        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddDays(-QuoteLookbackDays);

        var bars = await FetchBarsAsync(mic, isin, from, to, symbol, ct).ConfigureAwait(false);
        // Newest-first walk that stops at the first bar WITHOUT "incomplete": the flag marks
        // the session still in progress (15-min delay), so its close is not final yet.
        var newest = bars.OrderByDescending(b => b.Date)
                         .FirstOrDefault(b => !b.Bar.Incomplete);
        if (newest.Bar is null)
            throw new MarketProviderException($"sparcero no completed bar for {symbol} in [{from:yyyy-MM-dd}, {to:yyyy-MM-dd}]");

        return BuildQuote(instrumentId, newest.Date, newest.Bar);
    }

    public async Task<IEnumerable<MarketQuote>> GetHistoryAsync(
        Guid instrumentId, string symbol, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new MarketProviderException("sparcero: SPARCERO_API_KEY is not configured");

        var (mic, isin) = SplitSymbol(symbol);
        var bars = await FetchBarsAsync(mic, isin, from, to, symbol, ct).ConfigureAwait(false);

        // Backfill wants the raw range as returned — incomplete bars included.
        return bars.OrderBy(b => b.Date)
                   .Select(b => BuildQuote(instrumentId, b.Date, b.Bar))
                   .ToList();
    }

    private async Task<List<(DateOnly Date, SparceroBar Bar)>> FetchBarsAsync(
        string mic, string isin, DateOnly from, DateOnly to, string symbol, CancellationToken ct)
    {
        var url = $"{baseUrl.TrimEnd('/')}/cgi/eod/?isin={Uri.EscapeDataString(isin)}" +
                  $"&operatingVenue={Uri.EscapeDataString(mic)}" +
                  $"&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&api_key={apiKey}";

        HttpResponseMessage response;
        try
        {
            response = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"sparcero transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"sparcero rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"sparcero HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        // Root is {currency: {date: bar}}; an empty root ({} — unknown ISIN/MIC) is empty.
        var bars = new List<(DateOnly, SparceroBar)>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var currency in doc.RootElement.EnumerateObject())
            {
                if (currency.Value.ValueKind != JsonValueKind.Object)
                    continue;
                // Keep only the venue's home-currency line. A foreign root is the same ISIN
                // quoted in another currency; merging it into the home series would mix
                // currencies and units (the backfill merge keys by date alone).
                if (!VenueHomeCurrency.TryGetValue(mic, out var homeCurrency)
                    || !string.Equals(currency.Name, homeCurrency, StringComparison.OrdinalIgnoreCase))
                    continue;
                // LSE (XLON) equities are quoted in pence, and Yahoo/EODHD store .L prices that
                // way; a Sparcero GBP root carries the major unit (pounds) — verified live:
                // HSBA.L 12.1541 (sparcero) vs 1215.4 (eodhd) on the same day, exactly ×100.
                // Scale so one instrument's series never mixes two units 100× apart.
                // shortcut: GBP→pence is the LSE convention, not a Sparcero guarantee — revisit
                // if Sparcero adds a GBP venue quoted in pounds, or a non-LSE GBP instrument.
                var scale = string.Equals(currency.Name, "GBP", StringComparison.OrdinalIgnoreCase) ? 100m : 1m;
                foreach (var day in currency.Value.EnumerateObject())
                {
                    if (day.Value.ValueKind != JsonValueKind.Object || !DateOnly.TryParse(day.Name, out var date))
                        continue;
                    // One day with a missing or null close (a halted session) must not discard
                    // the whole history: skip the day and leave the gap rather than fail the
                    // range. A systematic shape change yields an empty list, which the callers
                    // already surface ("no completed bar" / "no provider returned history").
                    if (!TryParseBar(day.Value, out var bar))
                        continue;
                    if (scale != 1m)
                        bar = bar with
                        {
                            Open = bar.Open * scale,
                            High = bar.High * scale,
                            Low = bar.Low * scale,
                            Close = bar.Close * scale,
                        };
                    bars.Add((date, bar));
                }
            }
        }
        return bars;
    }

    private static bool TryParseBar(JsonElement bar, out SparceroBar result)
    {
        result = default!;
        if (!bar.TryGetProperty("c", out var close)
            || (close.ValueKind != JsonValueKind.Number && close.ValueKind != JsonValueKind.String))
            return false;

        var open = GetNullableDecimal(bar, "o") ?? 0m;
        var high = GetNullableDecimal(bar, "h") ?? 0m;
        var low = GetNullableDecimal(bar, "l") ?? 0m;
        var closeValue = close.ValueKind == JsonValueKind.String
            ? decimal.Parse(close.GetString()!, CultureInfo.InvariantCulture)
            : close.GetDecimal();
        long? volume = null;
        if (bar.TryGetProperty("v", out var v) && (v.ValueKind == JsonValueKind.Number || v.ValueKind == JsonValueKind.String))
            volume = v.ValueKind == JsonValueKind.String
                ? long.Parse(v.GetString()!, CultureInfo.InvariantCulture)
                : v.GetInt64();
        var incomplete = bar.TryGetProperty("incomplete", out var inc)
            && inc.ValueKind == JsonValueKind.True;

        result = new SparceroBar(open, high, low, closeValue, volume, incomplete);
        return true;
    }

    private static (string Mic, string Isin) SplitSymbol(string symbol)
    {
        var parts = symbol.Split(':', 2);
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
            throw new MarketProviderException($"sparcero symbol must be MIC:ISIN, got '{symbol}'");
        return (parts[0], parts[1]);
    }

    private MarketQuote BuildQuote(Guid instrumentId, DateOnly date, SparceroBar bar)
    {
        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: date,
            Open: bar.Open,
            High: bar.High,
            Low: bar.Low,
            Close: bar.Close,
            Volume: bar.Volume,
            // The eod root key is the currency code; the bar itself carries none.
            Currency: null,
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
            JsonValueKind.String when decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) => parsed,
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