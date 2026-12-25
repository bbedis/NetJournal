using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Infrastructure.Repositories;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The backfill handler (run mode `backfill`) differs from collect in one decisive way: it does
// not stop at the first provider that answers. It walks the WHOLE ordered chain, merges every
// position's history into one set per instrument (union by date, a solid source beating Yahoo),
// and writes that once — so a multi-year window is reachable even though the shallow solid
// source at position 0 holds only a year. These tests pin the merge, the quota gate, the run-row
// lifecycle, and the two things a backfill must never do: mutate instrument rows, or guess.
public class BackfillMarketHandlerTests
{
    private static readonly DateTime Uow = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly D1 = new(2026, 6, 1);
    private static readonly DateOnly D2 = new(2026, 6, 2);
    private static readonly DateOnly D3 = new(2026, 6, 3);

    private static MarketProvider Provider(string name, bool enabled = true, int? perMin = null,
        int? perDay = null, int? perMonth = null)
        => new(Guid.NewGuid(), name, "https://example.test", null, perMin, perDay, perMonth, enabled);

    private static MarketInstrument Instrument(Guid providerId, string symbol = "AAPL", bool enabled = true)
        => new(Guid.NewGuid(), symbol, "Apple Inc.", "stock", null, "US", "USD", providerId, "daily", enabled);

    private static MarketInstrumentSource Source(Guid instrumentId, Guid providerId, string symbol, int position)
        => new(Guid.NewGuid(), instrumentId, providerId, symbol, position);

    private static MarketQuote Bar(Guid instrumentId, DateOnly date, string provider)
        => new(Guid.NewGuid(), instrumentId, date, 100m, 110m, 90m, 105m, 1000, "USD", provider, Uow);

    private static (
        IMarketProviderRepository providers,
        IMarketInstrumentRepository instruments,
        IMarketInstrumentSourceRepository sources,
        IMarketQuoteRepository quotes,
        IMarketProviderUsageRepository usage,
        IMarketRunRepository runs,
        IMarketDataProviderFactory factory) Setup()
    {
        var providers = Substitute.For<IMarketProviderRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        var sources = Substitute.For<IMarketInstrumentSourceRepository>();
        var quotes = Substitute.For<IMarketQuoteRepository>();
        var usage = Substitute.For<IMarketProviderUsageRepository>();
        var runs = Substitute.For<IMarketRunRepository>();
        var factory = Substitute.For<IMarketDataProviderFactory>();
        return (providers, instruments, sources, quotes, usage, runs, factory);
    }

    private static BackfillMarketHandler NewHandler(
        IMarketProviderRepository providers,
        IMarketInstrumentRepository instruments,
        IMarketInstrumentSourceRepository sources,
        IMarketQuoteRepository quotes,
        IMarketProviderUsageRepository usage,
        IMarketRunRepository runs,
        IMarketDataProviderFactory factory)
        => new(providers, instruments, sources, quotes, usage, runs, factory,
            Substitute.For<IPublishEndpoint>(), NullLogger<BackfillMarketHandler>.Instance);

    private static BackfillMarketCommand Command(DateOnly from) => new(from, 1, Uow);

    [Fact]
    public async Task Backfill_MergesWholeChain_SolidBeatsYahooAndYahooFillsGaps()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var eodhd = Provider("eodhd");
        var yahoo = Provider("yahoo");
        var instrument = Instrument(eodhd.Id, "^GSPC");
        var eodhdData = Substitute.For<IMarketDataProvider>();
        var yahooData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(eodhdData);
        factory.Create("yahoo").Returns(yahooData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd, yahoo]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "GSPC.INDX", 0), Source(instrument.Id, yahoo.Id, "^GSPC", 1)]);

        // EODHD (solid) covers D1..D2; Yahoo (unofficial) covers the D2 overlap plus a D3 gap.
        IEnumerable<MarketQuote> eodhdBars = [Bar(instrument.Id, D1, "eodhd"), Bar(instrument.Id, D2, "eodhd")];
        IEnumerable<MarketQuote> yahooBars = [Bar(instrument.Id, D2, "yahoo"), Bar(instrument.Id, D3, "yahoo")];
        eodhdData.GetHistoryAsync(instrument.Id, "GSPC.INDX", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(eodhdBars);
        yahooData.GetHistoryAsync(instrument.Id, "^GSPC", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(yahooBars);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(Command(new DateOnly(2021, 1, 1)), CancellationToken.None);

        // Three unique dates: the D2 conflict keeps the solid bar, Yahoo contributes only D3.
        await quotes.Received(3).UpsertAsync(Arg.Any<MarketQuote>(), Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(
            Arg.Is<MarketQuote>(q => q.QuoteDate == D2 && q.Provider == "eodhd"), Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(
            Arg.Is<MarketQuote>(q => q.QuoteDate == D3 && q.Provider == "yahoo"), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(3);
        result.InstrumentsTotal.Should().Be(1);
    }

    [Fact]
    public async Task Backfill_DeepSolidSourceAtALaterPosition_FillsTheGapAndEarlierSolidStays()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var eodhd = Provider("eodhd");          // position 0: shallow solid (a year)
        var fmp = Provider("fmp");              // position 1: deep solid (10+ years)
        var instrument = Instrument(eodhd.Id, "^GSPC");
        var eodhdData = Substitute.For<IMarketDataProvider>();
        var fmpData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(eodhdData);
        factory.Create("fmp").Returns(fmpData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd, fmp]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "GSPC.INDX", 0), Source(instrument.Id, fmp.Id, "^GSPC", 1)]);

        IEnumerable<MarketQuote> eodhdBars = [Bar(instrument.Id, D2, "eodhd")];
        IEnumerable<MarketQuote> fmpBars = [Bar(instrument.Id, D1, "fmp"), Bar(instrument.Id, D2, "fmp")];
        eodhdData.GetHistoryAsync(instrument.Id, "GSPC.INDX", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(eodhdBars);
        fmpData.GetHistoryAsync(instrument.Id, "^GSPC", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(fmpBars);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(Command(new DateOnly(2015, 1, 1)), CancellationToken.None);

        // D1 only the deep source has → it lands from fmp; D2 both have → the earlier solid stays.
        await quotes.Received(2).UpsertAsync(Arg.Any<MarketQuote>(), Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(
            Arg.Is<MarketQuote>(q => q.QuoteDate == D1 && q.Provider == "fmp"), Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(
            Arg.Is<MarketQuote>(q => q.QuoteDate == D2 && q.Provider == "eodhd"), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(2);
    }

    [Fact]
    public async Task Backfill_ProviderWithoutHistory_MovesToTheNextPosition()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var frankfurter = Provider("frankfurter");
        var yahoo = Provider("yahoo");
        var instrument = Instrument(frankfurter.Id, "XAU");
        var frankData = Substitute.For<IMarketDataProvider>();
        var yahooData = Substitute.For<IMarketDataProvider>();
        factory.Create("frankfurter").Returns(frankData);
        factory.Create("yahoo").Returns(yahooData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([frankfurter, yahoo]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, frankfurter.Id, "XAU", 0), Source(instrument.Id, yahoo.Id, "GC=F", 1)]);

        frankData.GetHistoryAsync(instrument.Id, "XAU", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(Task.FromException<IEnumerable<MarketQuote>>(
            new NotSupportedException("frankfurter does not support historical quotes")));
        IEnumerable<MarketQuote> yahooBars = [Bar(instrument.Id, D1, "yahoo")];
        yahooData.GetHistoryAsync(instrument.Id, "GC=F", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(yahooBars);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(Command(new DateOnly(2021, 1, 1)), CancellationToken.None);

        // The unsupported position was still counted, then yielded nothing; Yahoo's bar landed.
        await usage.Received(1).RecordCallAsync(frankfurter.Id, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(
            Arg.Is<MarketQuote>(q => q.Provider == "yahoo"), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
    }

    [Fact]
    public async Task Backfill_QuotaExhausted_SkipsThatProviderAndFallsThrough()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var drained = Provider("eodhd", perDay: 5);
        var yahoo = Provider("yahoo");
        var instrument = Instrument(drained.Id, "^GSPC");
        var drainedData = Substitute.For<IMarketDataProvider>();
        var yahooData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(drainedData);
        factory.Create("yahoo").Returns(yahooData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([drained, yahoo]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, drained.Id, "GSPC.INDX", 0), Source(instrument.Id, yahoo.Id, "^GSPC", 1)]);
        // 5 of 5 already spent on the drained provider today.
        usage.CountCallsAsync(drained.Id, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(5);
        IEnumerable<MarketQuote> yahooBars = [Bar(instrument.Id, D1, "yahoo")];
        yahooData.GetHistoryAsync(instrument.Id, "^GSPC", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(yahooBars);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(Command(new DateOnly(2021, 1, 1)), CancellationToken.None);

        await usage.DidNotReceive().RecordCallAsync(drained.Id, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(
            Arg.Is<MarketQuote>(q => q.Provider == "yahoo"), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
    }

    [Fact]
    public async Task Backfill_NeverMutatesInstrumentRows()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var eodhd = Provider("eodhd");
        var instrument = Instrument(eodhd.Id);
        var eodhdData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(eodhdData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "AAPL", 0)]);
        IEnumerable<MarketQuote> bars = [Bar(instrument.Id, D1, "eodhd")];
        eodhdData.GetHistoryAsync(instrument.Id, "AAPL", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(bars);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        await handler.HandleAsync(Command(new DateOnly(2021, 1, 1)), CancellationToken.None);

        // A backfill must not move the collect schedule's state (NextAttemptAt / LastFetchedAt).
        await instruments.DidNotReceive().UpdateAsync(Arg.Any<MarketInstrument>(), Arg.Any<CancellationToken>());
        await instruments.DidNotReceive().InsertAsync(Arg.Any<MarketInstrument>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Backfill_OpensAndClosesARunRow()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var eodhd = Provider("eodhd");
        var instrument = Instrument(eodhd.Id);
        var eodhdData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(eodhdData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "AAPL", 0)]);
        IEnumerable<MarketQuote> bars = [Bar(instrument.Id, D1, "eodhd")];
        eodhdData.GetHistoryAsync(instrument.Id, "AAPL", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(bars);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        await handler.HandleAsync(Command(new DateOnly(2021, 1, 1)), CancellationToken.None);

        await runs.Received(1).InsertAsync(
            Arg.Is<MarketRun>(r => r.RunMode == "backfill" && r.Status == "running"), Arg.Any<CancellationToken>());
        await runs.Received(1).CompleteAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime>(), "succeeded", 1, 1, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Backfill_InvertedWindow_ClampsFromToTheDayBefore()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var eodhd = Provider("eodhd");
        var instrument = Instrument(eodhd.Id);
        var eodhdData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(eodhdData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "AAPL", 0)]);
        IEnumerable<MarketQuote> bars = [Bar(instrument.Id, D1, "eodhd")];
        eodhdData.GetHistoryAsync(instrument.Id, "AAPL", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(bars);

        // From is AFTER "today" (Uow = 2026-12-16): an inverted window must clamp to yesterday.
        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        await handler.HandleAsync(
            new BackfillMarketCommand(new DateOnly(2026, 12, 20), 1, Uow), CancellationToken.None);

        await eodhdData.Received(1).GetHistoryAsync(
            instrument.Id, "AAPL", new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 16),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Backfill_NoProviderReturnsAnything_WritesNothing()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory) = Setup();
        var eodhd = Provider("eodhd");
        var instrument = Instrument(eodhd.Id);
        var eodhdData = Substitute.For<IMarketDataProvider>();
        factory.Create("eodhd").Returns(eodhdData);

        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd]);
        instruments.GetAllAsync(Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "AAPL", 0)]);
        eodhdData.GetHistoryAsync(instrument.Id, "AAPL", Arg.Any<DateOnly>(), Arg.Any<DateOnly>(),
                Arg.Any<CancellationToken>()).Returns(Enumerable.Empty<MarketQuote>());

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(Command(new DateOnly(2021, 1, 1)), CancellationToken.None);

        await quotes.DidNotReceive().UpsertAsync(Arg.Any<MarketQuote>(), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(0);
    }
}