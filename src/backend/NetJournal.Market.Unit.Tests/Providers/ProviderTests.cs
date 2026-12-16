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
                ["FMP_API_KEY"] = "k"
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

    // ---------- MarketHttp ----------

    [Fact]
    public void MarketHttp_SetsBaseAddressAndHonestUserAgent()
    {
        var client = MarketHttp.Create("https://api.frankfurter.dev/v2");

        client.BaseAddress!.ToString().Should().Be("https://api.frankfurter.dev/v2");
        client.DefaultRequestHeaders.UserAgent.ToString().Should().Contain("NetJournal-Market/1.0");
    }
}