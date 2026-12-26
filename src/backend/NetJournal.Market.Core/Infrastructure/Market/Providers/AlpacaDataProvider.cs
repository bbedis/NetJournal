using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;

namespace NetJournal.Market.Infrastructure.Market.Providers;

/// <summary>
/// Alpaca Markets wrapper (Market Data API). Auth is a key+secret PAIR carried as two HEADERS —
/// <c>APCA-API-KEY-ID</c> / <c>APCA-API-SECRET-KEY</c> — never a query param, so the secret cannot
/// leak into the URL, <c>market_provider</c>, or a log line.
///
/// Endpoint shape VERIFIED by live probe on 2026-12-26:
/// <c>GET {base}/v2/stocks/{symbol}/bars?timeframe=1Day&amp;feed=iex&amp;start=..&amp;end=..&amp;adjustment=raw</c>
/// answering <c>{"bars":[{"o","h","l","c","v","n","t","vw"}]}</c> — SHORT keys, ascending by date,
/// where <c>t</c> is an ISO-8601 UTC stamp at 05:00Z (market open in ET) so its date part IS the
/// market date, and <c>v</c> is volume (<c>n</c> is trade count, deliberately not mapped).
/// The free plan is IEX-only: omitting <c>feed</c> on a recent window answers 403.
///
/// The window is effectively REQUIRED: the same call without <c>start</c>/<c>end</c> answers
/// <c>{"bars":null}</c> (observed live, same day), so <see cref="GetDailyQuoteAsync"/> computes a
/// recent window and takes the newest bar rather than asking the API for "latest".
/// 429/5xx → <see cref="MarketProviderException"/> with the server delay when present.
/// </summary>
public class AlpacaDataProvider : IMarketDataProvider
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _keyId;
    private readonly string _secret;

    public string ProviderName => "alpaca";

    public AlpacaDataProvider(HttpClient httpClient, string baseUrl, string keyId, string secret)
    {
        _http = httpClient;
        _baseUrl = baseUrl;
        _keyId = keyId;
        _secret = secret;

        // Set once on the per-instance client: the factory gives this provider its own HttpClient,
        // so the pair cannot be shared onto another provider. Empty values are skipped here and
        // rejected at call time, so a mis-seeded row fails loudly instead of at construction.
        if (!string.IsNullOrWhiteSpace(keyId) && !string.IsNullOrWhiteSpace(secret))
        {
            httpClient.DefaultRequestHeaders.Add("APCA-API-KEY-ID", keyId);
            httpClient.DefaultRequestHeaders.Add("APCA-API-SECRET-KEY", secret);
        }
    }

    public async Task<MarketQuote> GetDailyQuoteAsync(Guid instrumentId, string symbol, CancellationToken ct = default)
    {
        // A 10-day lookback: enough to clear a weekend or holiday and still land on the newest
        // bar, short enough not to spend much of the allowance on a single instrument.
        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        using var doc = await ReadBarsAsync(symbol, to.AddDays(-10), to, ct).ConfigureAwait(false);
        var bars = BarsOf(doc);
        if (bars.Count == 0)
            throw new MarketProviderException($"alpaca returned no bars for {symbol} in the last 10 days");

        // Ascending by date — the newest is last.
        return ToQuote(bars[^1], instrumentId);
    }

    public async Task<IEnumerable<MarketQuote>> GetHistoryAsync(
        Guid instrumentId, string symbol, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        using var doc = await ReadBarsAsync(symbol, from, to, ct).ConfigureAwait(false);
        // An empty result is legal here (weekends, holidays, a symbol with no coverage); a
        // failure is not, and ReadBarsAsync throws for those.
        return BarsOf(doc).Select(b => ToQuote(b, instrumentId)).ToList();
    }

    // A JsonElement is a WINDOW INTO its JsonDocument, so the document outlives this method and
    // the CALLER owns its disposal — disposing it here would leave the caller reading freed memory.
    private static List<JsonElement> BarsOf(JsonDocument doc)
        => doc.RootElement.TryGetProperty("bars", out var bars) && bars.ValueKind == JsonValueKind.Array
            ? bars.EnumerateArray().ToList()
            : []; // "bars":null means no window or no coverage — empty, not a fault.

    // The document is returned undisposed on purpose; see BarsOf.
    private async Task<JsonDocument> ReadBarsAsync(
        string symbol, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_keyId) || string.IsNullOrWhiteSpace(_secret))
            throw new MarketProviderException("alpaca: ALPACA_API_KEY_ID and ALPACA_API_SECRET must both be configured");

        var url = $"{_baseUrl.TrimEnd('/')}/v2/stocks/{Uri.EscapeDataString(symbol)}/bars" +
                  // feed=iex is not optional on the free plan: the default (SIP) answers
                  // 403 "subscription does not permit querying recent SIP data" for a recent
                  // window (both observed live 2026-12-26). The trade-off is real — IEX bars are
                  // one exchange's print, so volume ran ~3% of SIP on the same day while the close
                  // agreed to the cent on one day and missed by $0.17 on another. Accepted: the
                  // alternative is no recent data at all on a free tier.
                  $"?timeframe=1Day&feed=iex&start={from:yyyy-MM-dd}&end={to:yyyy-MM-dd}&adjustment=raw";

        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new MarketProviderException($"alpaca transport error for {symbol}: {ex.Message}");
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = ParseRetryAfter(response.Headers.RetryAfter);
            response.Dispose();
            throw new MarketProviderException($"alpaca rate limited for {symbol}", retryAfter);
        }

        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new MarketProviderException($"alpaca HTTP {code} for {symbol}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private static MarketQuote ToQuote(JsonElement bar, Guid instrumentId)
    {
        if (!bar.TryGetProperty("c", out var close) || close.ValueKind != JsonValueKind.Number)
            throw new MarketProviderException("alpaca malformed bar: missing numeric \"c\" (close)");
        if (!bar.TryGetProperty("t", out var dateElement) || dateElement.ValueKind != JsonValueKind.String)
            throw new MarketProviderException("alpaca malformed bar: missing string \"t\" (timestamp)");

        // "2026-12-15T05:00:00Z" — the date part is the market date; parse the leading 10 chars.
        var raw = dateElement.GetString()!;
        var quoteDate = raw.Length >= 10 ? DateOnly.Parse(raw[..10], CultureInfo.InvariantCulture) : DateOnly.Parse(raw);

        return new MarketQuote(
            Id: Guid.NewGuid(),
            InstrumentId: instrumentId,
            QuoteDate: quoteDate,
            Open: GetNullableDecimal(bar, "o"),
            High: GetNullableDecimal(bar, "h"),
            Low: GetNullableDecimal(bar, "l"),
            Close: close.GetDecimal(),
            // "v" is volume; "n" (trade count) is not mapped — MarketQuote has no column for it.
            Volume: GetNullableInt64(bar, "v"),
            // Alpaca bars carry no currency field; null is honest rather than assuming USD.
            Currency: null,
            Provider: "alpaca",
            CollectedAt: DateTime.UtcNow);
    }

    private static decimal? GetNullableDecimal(JsonElement bar, string name)
        => bar.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : null;

    private static long? GetNullableInt64(JsonElement bar, string name)
        => bar.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt64()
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