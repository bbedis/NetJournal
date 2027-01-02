using System.Net;
using Bogus;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Infrastructure.Market;
using NetJournal.Market.Infrastructure.Market.Providers;
using NetJournal.Market.Unit.Tests.Infrastructure;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Providers;

// Provider wrappers are pure HTTP-parse units: every test drives the wrapper with a fake
// handler (no live network) and asserts the parsed MarketQuote, the typed 429 exception with
// its server delay, and the clear missing-key message.
public class ProviderTests
{
    private static HttpClient NewClient(FakeHttpHandler handler)
        => new(handler) { BaseAddress = new Uri("https://example.test") };

    // Response builders (static, unlike the instance methods they mirror on FakeHttpHandler).
    private static HttpResponseMessage Ok(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private static HttpResponseMessage RateLimited(string? retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter is not null)
            response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    private static MarketProviderException ActThrows(Func<Task> act)
    {
        var ex = Assert.ThrowsAsync<MarketProviderException>(act).GetAwaiter().GetResult();
        return ex;
    }

    // ---------- Frankfurter ----------

    [Fact]
    public async Task Frankfurter_MetalRate_IsInvertedIntoAPrice()
    {
        // Frankfurter quotes a metal as OUNCES PER USD, not as a price: 0.00025 XAU/USD is
        // 4000 USD per ounce. Storing the raw rate would put a sub-unit number in the quote.
        var json = """{"date":"2026-12-15","base":"USD","quote":"XAU","rate":0.00025}""";
        var provider = new FrankfurterDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test/v2");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "XAU");

        quote.InstrumentId.Should().Be(instrumentId);
        quote.Provider.Should().Be("frankfurter");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 15));
        quote.Close.Should().Be(4000m);
        quote.Currency.Should().Be("USD");
        quote.Open.Should().BeNull();
        quote.Volume.Should().BeNull();
    }

    [Fact]
    public async Task Frankfurter_NonMetalPair_IsStoredAsIs()
    {
        var json = """{"date":"2026-12-15","base":"USD","quote":"EUR","rate":0.85}""";
        var provider = new FrankfurterDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test/v2");

        var quote = await provider.GetDailyQuoteAsync(Guid.NewGuid(), "EUR");

        quote.Close.Should().Be(0.85m);
        quote.Currency.Should().Be("EUR");
    }

    [Fact]
    public async Task Frankfurter_SlashSymbol_SplitsBaseAndQuote()
    {
        var json = """{"date":"2026-12-15","base":"EUR","quote":"XAG","rate":48.2}""";
        var handler = new FakeHttpHandler(Ok(json));
        var provider = new FrankfurterDataProvider(NewClient(handler), "https://example.test/v2");

        await provider.GetDailyQuoteAsync(Guid.NewGuid(), "EUR/XAG");

        handler.Requests.Single().RequestUri!.ToString().Should().Be("https://example.test/v2/rate/EUR/XAG");
    }

    [Fact]
    public async Task Frankfurter_RateLimited_ThrowsWithRetryAfter()
    {
        var handler = new FakeHttpHandler(RateLimited("120"));
        var provider = new FrankfurterDataProvider(NewClient(handler), "https://example.test/v2");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XAU"));

        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(120));
        ex.Message.Should().Contain("frankfurter");
    }

    [Fact]
    public async Task Frankfurter_MalformedResponse_Throws()
    {
        var provider = new FrankfurterDataProvider(NewClient(new FakeHttpHandler(Ok("""{"oops":true}"""))), "https://example.test/v2");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XAU");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    // ---------- EODHD ----------

    [Fact]
    public async Task Eodhd_ParsesNewestBar_AsQuote()
    {
        var json = """
            [{"date":"2026-12-15","open":100.5,"high":102.0,"low":99.1,"close":101.25,"adjusted_close":101.0,"volume":1234567},
             {"date":"2026-12-12","open":99.0,"high":100.0,"low":98.0,"close":99.5,"adjusted_close":99.3,"volume":2000000}]
            """;
        var handler = new FakeHttpHandler(Ok(json));
        var provider = new EodhdDataProvider(NewClient(handler), "https://example.test/api/eod", "k1");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "AAPL.US");

        quote.InstrumentId.Should().Be(instrumentId);
        quote.Provider.Should().Be("eodhd");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 15));
        quote.Open.Should().Be(100.5m);
        quote.High.Should().Be(102.0m);
        quote.Low.Should().Be(99.1m);
        quote.Close.Should().Be(101.25m);
        quote.Volume.Should().Be(1234567);
        handler.Requests.Single().RequestUri!.Query.Should().Contain("api_token=k1");
    }

    [Fact]
    public async Task Eodhd_MissingKey_ThrowsClearMessage()
    {
        var provider = new EodhdDataProvider(NewClient(new FakeHttpHandler(Ok("[]"))), "https://example.test", "");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        var ex = await act.Should().ThrowAsync<MarketProviderException>();
        ex.Which.Message.Should().Contain("EODHD_API_KEY");
    }

    [Fact]
    public async Task Eodhd_EmptyArray_Throws()
    {
        var provider = new EodhdDataProvider(NewClient(new FakeHttpHandler(Ok("[]"))), "https://example.test", "k1");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    [Fact]
    public async Task Eodhd_RateLimited_ThrowsWithRetryAfter()
    {
        var provider = new EodhdDataProvider(NewClient(new FakeHttpHandler(RateLimited("60"))), "https://example.test", "k1");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL"));

        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(60));
    }

    // ---------- Twelve Data ----------

    [Fact]
    public async Task TwelveData_ParsesNewestValue_AsQuote()
    {
        var json = """
            {"meta":{"symbol":"AAPL","interval":"1day","currency":"USD"},"values":[
              {"datetime":"2026-12-15","open":"332.21","high":"333.37","low":"327.65","close":"327.68","volume":"39657586"},
              {"datetime":"2026-12-14","open":"339.73","high":"340.46","low":"331.28","close":"332.67","volume":"46795800"}]}
            """;
        var provider = new TwelveDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "AAPL");

        quote.InstrumentId.Should().Be(instrumentId);
        quote.Provider.Should().Be("twelvedata");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 15));
        quote.Open.Should().Be(332.21m);
        quote.Close.Should().Be(327.68m);
        quote.Volume.Should().Be(39657586);
        quote.Currency.Should().Be("USD");
    }

    [Fact]
    public async Task TwelveData_MissingKey_ThrowsClearMessage()
    {
        var provider = new TwelveDataProvider(NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        var ex = await act.Should().ThrowAsync<MarketProviderException>();
        ex.Which.Message.Should().Contain("TWELVEDATA_API_KEY");
    }

    [Fact]
    public async Task TwelveData_EmptyValues_Throws()
    {
        var provider = new TwelveDataProvider(NewClient(new FakeHttpHandler(Ok("""{"meta":{},"values":[]}"""))), "https://example.test", "k1");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    [Fact]
    public async Task TwelveData_RateLimited_Throws()
    {
        var provider = new TwelveDataProvider(NewClient(new FakeHttpHandler(RateLimited(null))), "https://example.test", "k1");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    // ---------- Alpha Vantage ----------

    [Fact]
    public async Task AlphaVantage_ParsesNewestDate_AsQuote()
    {
        var json = """
            {"Meta Data":{"1. Information":"Daily Prices"},"Time Series (Daily)":{
              "2026-12-15":{"1. open":"100.0000","2. high":"102.0000","3. low":"99.0000","4. close":"101.0000","5. volume":"1000"},
              "2026-12-12":{"1. open":"99.0000","2. high":"100.0000","3. low":"98.0000","4. close":"99.5000","5. volume":"2000"}}}
            """;
        var provider = new AlphaVantageDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "IBM");

        quote.Provider.Should().Be("alphavantage");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 15));
        quote.Close.Should().Be(101.0m);
        quote.Volume.Should().Be(1000);
    }

    [Fact]
    public async Task AlphaVantage_InformationKey_ThrowsClearMessage()
    {
        var json = """{"Information":"The **demo** API key is for demo purposes only."}""";
        var provider = new AlphaVantageDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "demo");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "IBM");

        var ex = await act.Should().ThrowAsync<MarketProviderException>();
        ex.Which.Message.Should().Contain("demo");
    }

    [Fact]
    public async Task AlphaVantage_MissingKey_ThrowsClearMessage()
    {
        var provider = new AlphaVantageDataProvider(NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "IBM");

        var ex = await act.Should().ThrowAsync<MarketProviderException>();
        ex.Which.Message.Should().Contain("ALPHAVANTAGE_API_KEY");
    }

    [Fact]
    public async Task AlphaVantage_RateLimited_Throws()
    {
        var provider = new AlphaVantageDataProvider(NewClient(new FakeHttpHandler(RateLimited("30"))), "https://example.test", "k1");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "IBM"));

        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
    }

    // ---------- Tiingo ----------

    [Fact]
    public async Task Tiingo_ParsesNewestBar_AsQuote()
    {
        var json = """
            [{"date":"2026-12-15T00:00:00.000Z","open":100.0,"high":102.0,"low":99.0,"close":101.0,"volume":1000,
              "adjOpen":100.0,"adjHigh":102.0,"adjLow":99.0,"adjClose":101.0,"adjVolume":1000,"divCash":0,"splitFactor":1}]
            """;
        var provider = new TiingoDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "AAPL");

        quote.Provider.Should().Be("tiingo");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 15));
        quote.Open.Should().Be(100.0m);
        quote.Close.Should().Be(101.0m);
        quote.Volume.Should().Be(1000);
    }

    [Fact]
    public async Task Tiingo_MissingKey_ThrowsClearMessage()
    {
        var provider = new TiingoDataProvider(NewClient(new FakeHttpHandler(Ok("[]"))), "https://example.test", "");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        var ex = await act.Should().ThrowAsync<MarketProviderException>();
        ex.Which.Message.Should().Contain("TIINGO_API_KEY");
    }

    [Fact]
    public async Task Tiingo_RateLimited_Throws()
    {
        var provider = new TiingoDataProvider(NewClient(new FakeHttpHandler(RateLimited(null))), "https://example.test", "k1");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    // ---------- Marketstack ----------

    [Fact]
    public async Task Marketstack_ParsesFirstDataRow_AsQuote()
    {
        var json = """
            {"pagination":{"limit":100,"offset":0,"count":1,"total":1},
             "data":[{"date":"2026-12-15T00:00:00+0000","open":100.0,"high":102.0,"low":99.0,"close":101.0,"volume":1000,"symbol":"AAPL","exchange":"XNAS"}]}
            """;
        var provider = new MarketstackDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "AAPL");

        quote.Provider.Should().Be("marketstack");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 15));
        quote.Open.Should().Be(100.0m);
        quote.Close.Should().Be(101.0m);
        quote.Volume.Should().Be(1000);
    }

    [Fact]
    public async Task Marketstack_MissingKey_ThrowsClearMessage()
    {
        var provider = new MarketstackDataProvider(NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        var ex = await act.Should().ThrowAsync<MarketProviderException>();
        ex.Which.Message.Should().Contain("MARKETSTACK_API_KEY");
    }

    [Fact]
    public async Task Marketstack_RateLimited_Throws()
    {
        var provider = new MarketstackDataProvider(NewClient(new FakeHttpHandler(RateLimited(null))), "https://example.test", "k1");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    // ---------- Factory ----------

    [Fact]
    public void Factory_KnownNames_ReturnWrappers_UnknownName_Throws()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EODHD_API_KEY"] = "k",
                ["TWELVEDATA_API_KEY"] = "k",
                ["ALPHAVANTAGE_API_KEY"] = "k",
                ["TIINGO_API_KEY"] = "k",
                ["MARKETSTACK_API_KEY"] = "k",
                ["FMP_API_KEY"] = "k",
                ["SPARCERO_API_KEY"] = "k"
            })
            .Build();
        var factory = new MarketDataProviderFactory(config);

        factory.Create("frankfurter").ProviderName.Should().Be("frankfurter");
        factory.Create("eodhd").ProviderName.Should().Be("eodhd");
        factory.Create("twelvedata").ProviderName.Should().Be("twelvedata");
        factory.Create("alphavantage").ProviderName.Should().Be("alphavantage");
        factory.Create("tiingo").ProviderName.Should().Be("tiingo");
        factory.Create("marketstack").ProviderName.Should().Be("marketstack");
        factory.Create("yahoo").ProviderName.Should().Be("yahoo");
        factory.Create("fmp").ProviderName.Should().Be("fmp");
        factory.Create("sparcero").ProviderName.Should().Be("sparcero");

        var act = () => factory.Create("finnhub");
        act.Should().Throw<ArgumentException>();
    }

    // ---------- Yahoo (unofficial) ----------

    [Fact]
    public async Task Yahoo_TakesTheNewestClosedBar_AsQuote()
    {
        // Yahoo orders bars oldest-first and leaves the current, unfinished bar null: walking
        // backwards must land on the last bar that actually closed.
        var epoch = 1765756800L;
        var json = """
            {"chart":{"result":[{"meta":{"currency":"USD","exchangeName":"NMS"},
            "timestamp":[1765756800,1765843200],
            "indicators":{"quote":[{"close":[320.5,null]}]}}],"error":null}}
            """;
        var provider = new YahooDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test");

        var quote = await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        quote.Provider.Should().Be("yahoo");
        quote.Close.Should().Be(320.5m);
        quote.Currency.Should().Be("USD");
        quote.QuoteDate.Should().Be(DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(epoch).DateTime));
    }

    [Fact]
    public async Task Yahoo_ErrorPayload_Throws()
    {
        var json = """{"chart":{"result":null,"error":{"code":"Not Found","description":"..."}}}""";
        var provider = new YahooDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "NOPE");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    // ---------- FMP ----------

    [Fact]
    public async Task Fmp_TakesTheNewestBar_AsQuote()
    {
        var json = """[{"symbol":"^GSPC","date":"2026-12-16","price":6927.3,"volume":236472814}]""";
        var provider = new FmpDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k");

        var quote = await provider.GetDailyQuoteAsync(Guid.NewGuid(), "^GSPC");

        quote.Provider.Should().Be("fmp");
        quote.Close.Should().Be(6927.3m);
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 16));
        quote.Volume.Should().Be(236472814L);
        // The endpoint returns no currency, so none is claimed.
        quote.Currency.Should().BeNull();
    }

    [Fact]
    public async Task Fmp_MissingKey_ThrowsWithAClearMessage()
    {
        var provider = new FmpDataProvider(NewClient(new FakeHttpHandler(Ok("[]"))), "https://example.test", "");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "^GSPC"));

        ex.Message.Should().Contain("FMP_API_KEY");
    }

    // ---------- Polygon (renamed Massive) ----------

    // Epoch-ms for the two bars every polygon test parses; June 1 and June 2, 2026 UTC.
    private static long EpochMs(int day) =>
        new DateTimeOffset(2026, 6, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    // Newest bar first in the payload on purpose: the wrapper must sort by date itself.
    private static string PolygonBody(long firstTs, long secondTs) =>
        $$"""{"ticker":"AAPL","queryCount":2,"resultsCount":2,"adjusted":true,"results":[{"v":1000000.0,"vw":101.5,"o":100.0,"c":105.5,"h":106.0,"l":99.5,"t":{{firstTs}}},{"v":2000000.0,"vw":102.5,"o":105.0,"c":104.0,"h":105.5,"l":103.0,"t":{{secondTs}}}]}""";

    [Fact]
    public async Task Polygon_History_ParsesBarsAscendingWhateverTheJsonOrder()
    {
        // The live response carries epoch-ms "t" and single-letter OHLCV keys; JSON order is
        // not guaranteed, so the wrapper must sort by date before it leaves.
        var json = PolygonBody(EpochMs(2), EpochMs(1)); // newest bar first in the payload
        var provider = new PolygonDataProvider(
            NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "key");

        var bars = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2))).ToList();

        bars.Should().HaveCount(2);
        bars[0].QuoteDate.Should().Be(new DateOnly(2026, 6, 1));
        bars[0].Close.Should().Be(104.0m);
        bars[1].QuoteDate.Should().Be(new DateOnly(2026, 6, 2));
        bars[1].Close.Should().Be(105.5m);
        bars[1].Open.Should().Be(100.0m);
        bars[1].High.Should().Be(106.0m);
        bars[1].Low.Should().Be(99.5m);
        bars[1].Volume.Should().Be(1000000L);
        bars[1].Provider.Should().Be("polygon");
        bars[1].Currency.Should().BeNull();
    }

    [Fact]
    public async Task Polygon_History_RequestsTheRangeEndpointWithTheApiKey()
    {
        var handler = new FakeHttpHandler(Ok(PolygonBody(EpochMs(1), EpochMs(2))));
        var provider = new PolygonDataProvider(NewClient(handler), "https://example.test", "key");

        await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2));

        var url = handler.Requests.Single().RequestUri!.ToString();
        url.Should().Contain("/v2/aggs/ticker/AAPL/range/1/day/2026-06-01/2026-06-02");
        url.Should().Contain("apiKey=key");
        url.Should().Contain("adjusted=true");
    }

    [Fact]
    public async Task Polygon_DailyQuote_TakesTheMostRecentBarOfAWindow()
    {
        var json = PolygonBody(EpochMs(2), EpochMs(1));
        var provider = new PolygonDataProvider(
            NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "key");

        var quote = await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        // Sorted ascending inside the wrapper, so "last" is the newest date, not the first row.
        quote.QuoteDate.Should().Be(new DateOnly(2026, 6, 2));
        quote.Close.Should().Be(105.5m);
    }

    [Fact]
    public async Task Polygon_EmptyWindow_IsEmptyNotAFailure()
    {
        var provider = new PolygonDataProvider(
            NewClient(new FakeHttpHandler(Ok("""{"ticker":"AAPL","resultsCount":0,"results":[]}"""))),
            "https://example.test", "key");

        var bars = await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2));

        bars.Should().BeEmpty();
    }

    [Fact]
    public async Task Polygon_RateLimited_ThrowsWithTheServerDelay()
    {
        var provider = new PolygonDataProvider(
            NewClient(new FakeHttpHandler(RateLimited("30"))), "https://example.test", "key");

        var ex = ActThrows(async () => await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2)));

        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Polygon_MissingKey_ThrowsWithAClearMessage()
    {
        var provider = new PolygonDataProvider(
            NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL"));

        ex.Message.Should().Contain("POLYGON_API_KEY");
    }

    // ---------- History on the existing wrappers ----------

    [Fact]
    public async Task Eodhd_History_AddsFromToAndSortsAscending()
    {
        var handler = new FakeHttpHandler(Ok(
            """[{"date":"2026-06-05","open":1.0,"high":2.0,"low":0.5,"close":1.5,"volume":10},{"date":"2026-06-01","open":3.0,"high":4.0,"low":2.5,"close":3.5,"volume":20}]"""));
        var provider = new EodhdDataProvider(NewClient(handler), "https://example.test", "key");

        var bars = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL.US", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 5))).ToList();

        var url = handler.Requests.Single().RequestUri!.ToString();
        url.Should().Contain("from=2026-06-01");
        url.Should().Contain("to=2026-06-05");
        bars[0].QuoteDate.Should().Be(new DateOnly(2026, 6, 1));
        bars[1].QuoteDate.Should().Be(new DateOnly(2026, 6, 5));
        bars[1].Close.Should().Be(1.5m);
    }

    [Fact]
    public async Task Tiingo_History_UsesStartEndDatesAndTrimsIsoTimestamps()
    {
        var handler = new FakeHttpHandler(Ok(
            """[{"date":"2026-06-01T00:00:00.000Z","open":1.0,"high":2.0,"low":0.5,"close":1.5,"volume":10},{"date":"2026-06-02T00:00:00.000Z","open":2.0,"high":3.0,"low":1.5,"close":2.5,"volume":20}]"""));
        var provider = new TiingoDataProvider(NewClient(handler), "https://example.test", "key");

        var bars = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2))).ToList();

        var url = handler.Requests.Single().RequestUri!.ToString();
        url.Should().Contain("startDate=2026-06-01");
        url.Should().Contain("endDate=2026-06-02");
        bars.Should().HaveCount(2);
        bars[0].QuoteDate.Should().Be(new DateOnly(2026, 6, 1));
        bars[1].QuoteDate.Should().Be(new DateOnly(2026, 6, 2));
    }

    [Fact]
    public async Task Yahoo_History_WalksTheParallelArraysAndSkipsNullCloses()
    {
        var t1 = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var t2 = new DateTimeOffset(2026, 6, 2, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var t3 = new DateTimeOffset(2026, 6, 3, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var json = """{"chart":{"result":[{"timestamp":[TS],"indicators":{"quote":[{"open":[1.0,2.0,null],"high":[3.0,4.0,5.0],"low":[0.5,1.5,2.5],"close":[105.0,null,107.5],"volume":[1000.0,2000.0,3000.0]}]},"meta":{"currency":"USD"}}]}}"""
            .Replace("TS", $"{t1},{t2},{t3}");
        var handler = new FakeHttpHandler(Ok(json));
        var provider = new YahooDataProvider(NewClient(handler), "https://example.test");

        var bars = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "AAPL", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 3))).ToList();

        var url = handler.Requests.Single().RequestUri!.ToString();
        url.Should().Contain($"period1={t1}");
        url.Should().Contain($"period2={t3 + 86400}"); // one day past `to` so the last day lands
        url.Should().Contain("interval=1d");
        // The null close (holiday) is skipped; the other two keep their array positions.
        bars.Should().HaveCount(2);
        bars[0].QuoteDate.Should().Be(new DateOnly(2026, 6, 1));
        bars[0].Open.Should().Be(1.0m);
        bars[1].QuoteDate.Should().Be(new DateOnly(2026, 6, 3));
        bars[1].Close.Should().Be(107.5m);
        bars[1].Volume.Should().Be(3000L);
    }

    [Fact]
    public async Task Frankfurter_GetHistory_ThrowsNotSupported()
    {
        // FX reference rates have no history endpoint in this wrapper; the backfill must see
        // the default's NotSupportedException and walk to the next chain position. Typed as the
        // interface because a default interface method is not reachable through the concrete type.
        IMarketDataProvider provider = new FrankfurterDataProvider(
            NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test/v2");

        var act = async () => await provider.GetHistoryAsync(
            Guid.NewGuid(), "XAU", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 2));

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    // ---------- Alpaca ----------

    private const string AlpacaBars = """
        {"bars":[
          {"o":100.5,"h":104.0,"l":99.1,"c":103.25,"v":1250000,"n":8421,"t":"2026-12-23T05:00:00Z","vw":101.9},
          {"o":103.3,"h":106.8,"l":102.0,"c":105.75,"v":980000,"n":6110,"t":"2026-12-24T05:00:00Z","vw":104.4}
        ]}
        """;

    [Fact]
    public async Task Alpaca_DailyQuote_TakesTheNewestBar_AndMapsShortKeys()
    {
        var handler = new FakeHttpHandler(Ok(AlpacaBars));
        var provider = new AlpacaDataProvider(NewClient(handler), "https://example.test", "id", "secret");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "AAPL");

        quote.InstrumentId.Should().Be(instrumentId);
        quote.Provider.Should().Be("alpaca");
        // The bars arrive ascending, so the newest — the one a "daily quote" means — is the last.
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 24));
        quote.Open.Should().Be(103.3m);
        quote.High.Should().Be(106.8m);
        quote.Low.Should().Be(102.0m);
        quote.Close.Should().Be(105.75m);
        quote.Volume.Should().Be(980000L);
        // Alpaca bars carry no currency field; assuming USD would be an invention.
        quote.Currency.Should().BeNull();
    }

    [Fact]
    public async Task Alpaca_CredentialsGoOnHeaders_AndTheWindowGoesInTheUrl()
    {
        var handler = new FakeHttpHandler(Ok(AlpacaBars));
        var provider = new AlpacaDataProvider(NewClient(handler), "https://example.test", "id", "secret");

        await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL");

        var request = handler.Requests.Single();
        request.Headers.GetValues("APCA-API-KEY-ID").Single().Should().Be("id");
        request.Headers.GetValues("APCA-API-SECRET-KEY").Single().Should().Be("secret");
        // A secret in the query string would reach market_provider and every log line.
        request.RequestUri!.Query.Should().NotContain("secret");
        // Without start/end Alpaca answers {"bars":null}, so the window is load-bearing.
        // Computed, not hardcoded: the provider anchors the window on UtcNow, so a literal
        // year here fails on every 1 January.
        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        request.RequestUri.Query
            .Should().Contain($"start={to.AddDays(-10):yyyy-MM-dd}")
            .And.Contain($"end={to:yyyy-MM-dd}");
        // The free plan is IEX-only; the default SIP feed 403s on a recent window.
        request.RequestUri.Query.Should().Contain("feed=iex");
        request.RequestUri.AbsolutePath.Should().Be("/v2/stocks/AAPL/bars");
    }

    [Fact]
    public async Task Alpaca_MissingSecret_ThrowsAtCallTime_NamingBoth()
    {
        // A mis-seeded row must fail loudly at the call, not silently as a 401 from Alpaca.
        var provider = new AlpacaDataProvider(NewClient(new FakeHttpHandler()), "https://example.test", "id", "  ");

        var ex = ActThrows(() => provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL"));

        ex.Message.Should().Contain("ALPACA_API_KEY_ID").And.Contain("ALPACA_API_SECRET");
    }

    [Fact]
    public async Task Alpaca_NullBars_IsAnEmptyHistoryButAFailedDailyQuote()
    {
        // Observed live: the same symbol answers {"bars":null} for a window with no coverage.
        // History treats that as "nothing to store"; a daily quote has nowhere to hide it.
        var historyProvider = new AlpacaDataProvider(
            NewClient(new FakeHttpHandler(Ok("""{"bars":null}"""))), "https://example.test", "id", "secret");
        var dailyProvider = new AlpacaDataProvider(
            NewClient(new FakeHttpHandler(Ok("""{"bars":null}"""))), "https://example.test", "id", "secret");

        (await historyProvider.GetHistoryAsync(
            Guid.NewGuid(), "ZZZ", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 26)))
            .Should().BeEmpty();

        ActThrows(() => dailyProvider.GetDailyQuoteAsync(Guid.NewGuid(), "ZZZ"))
            .Message.Should().Contain("no bars");
    }

    [Fact]
    public async Task Alpaca_RateLimited_CarriesTheServerDelay()
    {
        var provider = new AlpacaDataProvider(
            NewClient(new FakeHttpHandler(RateLimited("12"))), "https://example.test", "id", "secret");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "AAPL"));

        ex.Message.Should().Contain("rate limited");
        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(12));
    }

    // ---------- MarketHttp ----------

    // ---------- Sparcero (MiFID II, MIC:ISIN symbols) ----------

    [Fact]
    public async Task Sparcero_SkipsIncompleteBar_AndStoresLastCompletedClose()
    {
        // The 15-min delay keeps today's bar "incomplete" for a while after the session gate
        // opens; storing it would persist an intraday print as the close. The walk must land
        // on the previous completed bar instead.
        var json = """
            {"EUR":{"2026-12-28":{"o":79.05,"h":79.74,"l":79.04,"c":79.71,"v":558071,"incomplete":true},
                   "2026-12-24":{"o":78.5,"h":79.08,"l":78.5,"c":78.89,"v":543944}}}
            """;
        var handler = new FakeHttpHandler(Ok(json));
        var provider = new SparceroDataProvider(NewClient(handler), "https://example.test", "k1");
        var instrumentId = Guid.NewGuid();

        var quote = await provider.GetDailyQuoteAsync(instrumentId, "XPAR:FR0000120271");

        quote.Provider.Should().Be("sparcero");
        quote.QuoteDate.Should().Be(new DateOnly(2026, 12, 24));
        quote.Close.Should().Be(78.89m);
        quote.Open.Should().Be(78.5m);
        quote.Volume.Should().Be(543944L);
        // The eod bar carries no currency field; the root key does, and the wrapper does not
        // dig it out — Currency stays null by design.
        quote.Currency.Should().BeNull();
        // MIC:ISIN must be split into isin + operatingVenue query params.
        handler.Requests.Single().RequestUri!.Query.Should().Contain("isin=FR0000120271").And.Contain("operatingVenue=XPAR");
    }

    [Fact]
    public async Task Sparcero_OnlyIncompleteBars_Throws()
    {
        var json = """{"EUR":{"2026-12-28":{"o":1,"h":1,"l":1,"c":1,"v":1,"incomplete":true}}}""";
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XPAR:FR0000120271"));

        ex.Message.Should().Contain("no completed bar");
    }

    [Fact]
    public async Task Sparcero_EmptyRoot_Throws()
    {
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "k1");

        var act = async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XPAR:FR0000120271");

        await act.Should().ThrowAsync<MarketProviderException>();
    }

    [Fact]
    public async Task Sparcero_MissingKey_ThrowsNamingTheEnvVar()
    {
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XPAR:FR0000120271"));

        ex.Message.Should().Contain("SPARCERO_API_KEY");
    }

    [Fact]
    public async Task Sparcero_BadSymbol_Throws()
    {
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok("{}"))), "https://example.test", "k1");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "BNP.PA"));

        ex.Message.Should().Contain("MIC:ISIN");
    }

    [Fact]
    public async Task Sparcero_RateLimited_ThrowsWithRetryAfter()
    {
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(RateLimited("30"))), "https://example.test", "k1");

        var ex = ActThrows(async () => await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XPAR:FR0000120271"));

        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
        ex.Message.Should().Contain("sparcero");
    }

    [Fact]
    public async Task Sparcero_History_ReturnsCompletedBarsAscending()
    {
        var json = """
            {"EUR":{"2026-12-24":{"o":78.5,"h":79.08,"l":78.5,"c":78.89,"v":543944},
                   "2026-12-23":{"o":78.77,"h":79.14,"l":78.1,"c":79.03,"v":2243049}}}
            """;
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var quotes = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "XPAR:FR0000120271", new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 28))).ToList();

        quotes.Should().HaveCount(2);
        quotes.Select(q => q.QuoteDate).Should().ContainInOrder(new DateOnly(2026, 12, 23), new DateOnly(2026, 12, 24));
    }

    [Fact]
    public async Task Sparcero_History_KeepsIncompleteBars()
    {
        // Backfill wants the raw range; the incomplete-skip is a collect-time guard only.
        var json = """{"EUR":{"2026-12-28":{"o":1,"h":1,"l":1,"c":2,"v":1,"incomplete":true}}}""";
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var quotes = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "XPAR:FR0000120271", new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 28))).ToList();

        quotes.Should().HaveCount(1);
        quotes[0].Close.Should().Be(2m);
    }

    [Fact]
    public async Task Sparcero_GbpRoot_ScalesToPence()
    {
        // LSE equities are stored in pence (Yahoo/EODHD convention); a Sparcero GBP root carries
        // the major unit. Verified live: HSBA.L 12.1541 (sparcero) vs 1215.4 (eodhd), exactly ×100.
        var json = """
            {"GBP":{"2026-12-30":{"o":12.05,"h":12.30,"l":12.00,"c":12.17,"v":9000000}}}
            """;
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var quote = await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XLON:GB0005405286");

        quote.Open.Should().Be(1205m);
        quote.High.Should().Be(1230m);
        quote.Low.Should().Be(1200m);
        quote.Close.Should().Be(1217m);
        quote.Volume.Should().Be(9000000L); // volume is a share count, never scaled
    }

    [Fact]
    public async Task Sparcero_EurRoot_NotScaled()
    {
        // The ×100 is the GBP/LSE convention only — an EUR root is already in the stored unit.
        var json = """{"EUR":{"2026-12-28":{"o":78.5,"h":79.08,"l":78.5,"c":78.89,"v":543944}}}""";
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var quote = await provider.GetDailyQuoteAsync(Guid.NewGuid(), "XPAR:FR0000120271");

        quote.Close.Should().Be(78.89m);
    }

    [Fact]
    public async Task Sparcero_MalformedDay_SkippedRestKept()
    {
        // One day with a missing close (a halted session) must not discard the whole history —
        // the old behaviour threw and lost every bar, which is how HSBA.L fell out of the chain.
        var json = """
            {"GBP":{"2026-12-30":{"o":12.05,"h":12.30,"l":12.00,"c":12.17,"v":9000000},
                   "2026-12-29":{"o":12.10,"h":12.20,"l":12.05,"v":100},
                   "2026-12-24":{"o":11.90,"h":12.00,"l":11.80,"c":11.95,"v":8000000}}}
            """;
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var quotes = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "XLON:GB0005405286", new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 31))).ToList();

        quotes.Should().HaveCount(2);
        quotes.Select(q => q.QuoteDate).Should().ContainInOrder(new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 30));
        quotes[1].Close.Should().Be(1217m); // scaled, and the day after the malformed one survived
    }

    [Fact]
    public async Task Sparcero_ForeignCurrencyRoots_Dropped_OnlyVenueHomeCurrencyKept()
    {
        // Live-verified (2026-12-31): one ISIN's eod response carries several currency roots —
        // HSBA.L came back as GBP + EUR + HKD + USD, AZN.L as GBP + EUR + SEK. The backfill merge
        // keys by date alone, so a foreign root landing on the same date as the home one used to
        // win or lose arbitrarily, mixing currencies and units 100x apart inside one series.
        // Only the venue's home currency (XLON -> GBP) may survive.
        var json = """
            {"GBP":{"2026-12-30":{"o":10.25,"h":10.40,"l":10.20,"c":10.388,"v":9000000},
                   "2026-12-29":{"o":10.30,"h":10.45,"l":10.25,"c":10.40,"v":8000000}},
             "EUR":{"2026-12-30":{"o":12.10,"h":12.30,"l":12.00,"c":12.12195,"v":100000}},
             "HKD":{"2026-12-29":{"o":108.0,"h":109.0,"l":107.0,"c":108.8,"v":50000}}}
            """;
        var provider = new SparceroDataProvider(NewClient(new FakeHttpHandler(Ok(json))), "https://example.test", "k1");

        var quotes = (await provider.GetHistoryAsync(
            Guid.NewGuid(), "XLON:GB0005405286", new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 31))).ToList();

        quotes.Should().HaveCount(2); // only the two GBP days; EUR and HKD roots dropped
        quotes.Select(q => q.QuoteDate).Should().ContainInOrder(new DateOnly(2026, 12, 29), new DateOnly(2026, 12, 30));
        quotes[0].Close.Should().Be(1040m);  // 10.40 x 100
        quotes[1].Close.Should().Be(1038.8m); // 10.388 x 100
    }

    // ---------- MarketHttp ----------

    [Fact]
    public void MarketHttp_SetsBaseAddressAndHonestUserAgent()
    {
        var client = MarketHttp.Create("https://api.frankfurter.dev/v2");

        client.BaseAddress!.ToString().Should().Be("https://api.frankfurter.dev/v2");
        client.DefaultRequestHeaders.UserAgent.ToString().Should().Contain("NetJournal-Market/1.0");
    }
}