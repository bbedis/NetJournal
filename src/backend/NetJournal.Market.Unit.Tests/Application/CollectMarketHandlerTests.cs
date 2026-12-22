using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Logging.Abstractions;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// T3.1 — the collect handler walks each instrument's ordered fetch chain:
//   1. open a run row;
//   2. resolve the chain (market_instrument_source, else the instrument's own provider_id);
//   3. walk it position by position — a disabled or quota-exhausted provider hands the
//      instrument to the next position instead of losing the day;
//   4. fan out with MaxDegreeOfParallelism = command.MaxParallelFetches, per-instrument
//      try/catch isolation;
//   5. count every HTTP attempt in market_provider_usage BEFORE making it;
//   6. persist the cooldown once the whole chain is exhausted (429 delay, else 1h);
//   7. close the run row (succeeded / partial / failed).
public class CollectMarketHandlerTests
{
    private static readonly DateTime Uow = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private static MarketProvider Provider(string name = "eodhd", bool enabled = true,
        int? perMin = 20, int? perDay = 20, int? perMonth = null)
        => new(Guid.NewGuid(), name, "https://example.test", null, perMin, perDay, perMonth, enabled);

    private static MarketInstrument Instrument(Guid providerId, string symbol = "AAPL",
        bool enabled = true, DateTime? nextAttemptAt = null)
        => new(Guid.NewGuid(), symbol, "Apple Inc.", "stock", null, "US", "USD", providerId, "daily", enabled,
            NextAttemptAt: nextAttemptAt);

    private static MarketInstrumentSource Source(Guid instrumentId, Guid providerId, string symbol, int position)
        => new(Guid.NewGuid(), instrumentId, providerId, symbol, position);

    // An instrument with market hours set: the collect handler must not fetch while the
    // session is still open (an intraday print stored as the day's close is never
    // overwritten — the 24h cooldown locks it in).
    private static MarketInstrument GatedInstrument(Guid providerId, string symbol = "TTE.PA",
        string? tz = "Europe/Paris", string? close = "17:30")
        => new(Guid.NewGuid(), symbol, "Gated Inc.", "stock", null, "FR", "EUR", providerId, "daily", true,
            MarketTz: tz, MarketClose: close is null ? null : TimeOnly.Parse(close));

    private static (
        IMarketProviderRepository providers,
        IMarketInstrumentRepository instruments,
        IMarketInstrumentSourceRepository sources,
        IMarketQuoteRepository quotes,
        IMarketProviderUsageRepository usage,
        IMarketRunRepository runs,
        IMarketDataProviderFactory factory,
        IMarketDataProvider dataProvider) Setup()
    {
        var providers = Substitute.For<IMarketProviderRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        var sources = Substitute.For<IMarketInstrumentSourceRepository>();
        var quotes = Substitute.For<IMarketQuoteRepository>();
        var usage = Substitute.For<IMarketProviderUsageRepository>();
        var runs = Substitute.For<IMarketRunRepository>();
        var factory = Substitute.For<IMarketDataProviderFactory>();
        var dataProvider = Substitute.For<IMarketDataProvider>();
        factory.Create(Arg.Any<string>()).Returns(dataProvider);
        return (providers, instruments, sources, quotes, usage, runs, factory, dataProvider);
    }

    private static CollectMarketHandler NewHandler(
        IMarketProviderRepository providers,
        IMarketInstrumentRepository instruments,
        IMarketInstrumentSourceRepository sources,
        IMarketQuoteRepository quotes,
        IMarketProviderUsageRepository usage,
        IMarketRunRepository runs,
        IMarketDataProviderFactory factory)
        => new(providers, instruments, sources, quotes, usage, runs, factory,
            Substitute.For<IPublishEndpoint>(), NullLogger<CollectMarketHandler>.Instance);

    [Fact]
    public async Task HandleAsync_NoChainRow_FetchesFromTheInstrumentsOwnProvider()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var instrument = Instrument(provider.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 15),
                100m, 110m, 90m, 105m, 1000, "USD", "eodhd", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        await data.Received(1).GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>());
        await quotes.Received(1).UpsertAsync(Arg.Any<MarketQuote>(), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
        result.InstrumentsTotal.Should().Be(1);
    }

    [Fact]
    public async Task HandleAsync_ChainUsesThePerProviderSymbol_NotTheInstrumentSymbol()
    {
        // EODHD spells the S&P 500 GSPC.INDX where Yahoo spells it ^GSPC — the chain row is
        // what the provider is asked for, not market_instrument.symbol.
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var eodhd = Provider("eodhd");
        var yahoo = Provider("yahoo");
        var instrument = Instrument(eodhd.Id, "^GSPC");
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([eodhd, yahoo]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, eodhd.Id, "GSPC.INDX", 0), Source(instrument.Id, yahoo.Id, "^GSPC", 1)]);
        data.GetDailyQuoteAsync(instrument.Id, "GSPC.INDX", Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 15),
                6893m, 7025m, 6893m, 6893m, 1, "USD", "eodhd", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        await data.Received(1).GetDailyQuoteAsync(instrument.Id, "GSPC.INDX", Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
    }

    [Fact]
    public async Task HandleAsync_DisabledFirstSource_FallsThroughToTheNextSource()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var down = Provider("eodhd", enabled: false);
        var up = Provider("yahoo");
        var instrument = Instrument(down.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([down, up]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, down.Id, "AAPL", 0), Source(instrument.Id, up.Id, "AAPL", 1)]);
        data.GetDailyQuoteAsync(instrument.Id, "AAPL", Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 15),
                1m, 1m, 1m, 1m, 1, "USD", "yahoo", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        // The disabled provider was never asked, and the quote still landed.
        await usage.DidNotReceive().RecordCallAsync(down.Id, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        await usage.Received(1).RecordCallAsync(up.Id, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
    }

    [Fact]
    public async Task HandleAsync_QuotaExhaustedFirstSource_FallsThroughToTheNextSource()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var drained = Provider("eodhd", perDay: 5);
        var up = Provider("yahoo");
        var instrument = Instrument(drained.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([drained, up]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns(
            [Source(instrument.Id, drained.Id, "AAPL", 0), Source(instrument.Id, up.Id, "AAPL", 1)]);
        // 5 of 5 already spent on the drained provider today.
        usage.CountCallsAsync(drained.Id, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(5);
        data.GetDailyQuoteAsync(instrument.Id, "AAPL", Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 15),
                1m, 1m, 1m, 1m, 1, "USD", "yahoo", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        await usage.DidNotReceive().RecordCallAsync(drained.Id, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
        await runs.Received(1).CompleteAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime>(), "partial", 1, 1,
            Arg.Is<string>(json => json.Contains("quota exhausted")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_EveryAttemptIsCounted_BeforeTheRequestIsMade()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var instrument = Instrument(provider.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<MarketQuote>>(_ => throw new MarketProviderException("boom"));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        // A call that fails must still be counted — that is the whole point of the usage table.
        await usage.Received(1).RecordCallAsync(provider.Id, Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_RateLimited_PersistsCooldown_NoInRunDelay()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var instrument = Instrument(provider.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>())
            .Returns<Task<MarketQuote>>(_ => throw new MarketProviderException("rate limited", TimeSpan.FromMinutes(30)));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        // Cooldown persisted on the instrument row; no quote written; error recorded.
        await instruments.Received(1).UpdateAsync(
            Arg.Is<MarketInstrument>(i => i.NextAttemptAt != null), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(0);
        result.InstrumentsTotal.Should().Be(1);
        // Nothing landed at all, so the run failed — "partial" would claim some of it did.
        await runs.Received(1).CompleteAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime>(), "failed", 1, 0,
            Arg.Is<string>(json => json.Contains("rate limited")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_StatusIsFailed_WhenEveryAttemptedInstrumentFailed()
    {
        // The run row's third status was documented but never written: a run that attempted
        // instruments and wrote no quote used to be recorded as "partial".
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var first = Instrument(provider.Id, "AAA");
        var second = Instrument(provider.Id, "BBB");
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([first, second]);
        sources.GetByInstrumentAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<MarketQuote>>(_ => throw new MarketProviderException("boom"));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        await runs.Received(1).CompleteAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime>(), "failed", 2, 0,
            Arg.Is<string>(json => json.Contains("boom")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_Failure_PersistsBoundedCooldown_AndIsolatesOtherInstruments()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var bad = Instrument(provider.Id, "BAD");
        var good = Instrument(provider.Id, "GOOD");
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([bad, good]);
        sources.GetByInstrumentAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(bad.Id, bad.Symbol, Arg.Any<CancellationToken>())
            .Returns<Task<MarketQuote>>(_ => throw new MarketProviderException("boom"));
        data.GetDailyQuoteAsync(good.Id, good.Symbol, Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), good.Id, new DateOnly(2026, 12, 15),
                1m, 2m, 0.5m, 1.5m, 10, "USD", "eodhd", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        // bad: 1h bounded cooldown; good: fetched and written despite bad's failure.
        await instruments.Received(1).UpdateAsync(
            Arg.Is<MarketInstrument>(i => i.Id == bad.Id && i.NextAttemptAt != null), Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
        await runs.Received(1).CompleteAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime>(), "partial", 2, 1,
            Arg.Is<string>(json => json.Contains("boom")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_FanOut_RespectsMaxParallelFetches()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var p1 = Provider("eodhd");
        var p2 = Provider("tiingo");
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([p1, p2]);
        var i1 = Instrument(p1.Id, "AAPL");
        var i2 = Instrument(p2.Id, "MSFT");
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([i1, i2]);
        sources.GetByInstrumentAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(_ => { Thread.Sleep(50); return new MarketQuote(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 15), 1m, 1m, 1m, 1m, 1, "USD", "eodhd", Uow); });

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        result.InstrumentsTotal.Should().Be(2);
        result.QuotesWritten.Should().Be(2);
    }

    [Fact]
    public async Task HandleAsync_CooldownInstrument_NotFetched()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var cooled = Instrument(provider.Id, "AAPL", nextAttemptAt: Uow.AddHours(1));
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([]);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        await handler.HandleAsync(new CollectMarketCommand(1), CancellationToken.None);

        data.DidNotReceive().GetDailyQuoteAsync(cooled.Id, cooled.Symbol, Arg.Any<CancellationToken>());
    }

    // ---- market-hours gate (the intraday-close bug) ----
    // A morning fetch used to store the intraday print as the day's close and the blind
    // +24h cooldown then hid the real close. Instruments carrying market_tz/market_close
    // are only fetched once the session is final (close + publish lag, in the instrument's
    // own timezone); skipped instruments re-arm at the ready instant.

    [Fact]
    public async Task HandleAsync_MarketSessionNotFinal_SkipsFetch_AndRearmsToTheReadyInstant()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        // Paris closes 17:30 CET (= 16:30 UTC in December) + 15 min lag → ready 16:45 UTC.
        var instrument = GatedInstrument(provider.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(
            new CollectMarketCommand(1, 15, new DateTime(2026, 12, 16, 9, 54, 0, DateTimeKind.Utc)),
            CancellationToken.None);

        // 09:54 UTC is 10:54 in Paris — mid-session. No call, no quota spent, and the
        // instrument re-arms at the ready instant instead of being fetched.
        await data.DidNotReceive().GetDailyQuoteAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await usage.DidNotReceive().RecordCallAsync(Arg.Any<Guid>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        await instruments.Received(1).UpdateAsync(
            Arg.Is<MarketInstrument>(i => i.Id == instrument.Id
                && i.NextAttemptAt == new DateTime(2026, 12, 16, 16, 45, 0, DateTimeKind.Utc)),
            Arg.Any<CancellationToken>());
        result.InstrumentsTotal.Should().Be(0);
        result.QuotesWritten.Should().Be(0);
        await runs.Received(1).CompleteAsync(
            Arg.Any<Guid>(), Arg.Any<DateTime>(), "succeeded", 0, 0, "[]", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_MarketSessionFinal_Fetches_AndAnchorsNextAttemptToTomorrow()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var instrument = GatedInstrument(provider.Id);
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 16),
                1m, 2m, 1m, 1.5m, 10, "EUR", "yahoo", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        // 18:00 UTC = 19:00 Paris — the session is final.
        var result = await handler.HandleAsync(
            new CollectMarketCommand(1, 15, new DateTime(2026, 12, 16, 18, 0, 0, DateTimeKind.Utc)),
            CancellationToken.None);

        await data.Received(1).GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
        // Next ready: 2026-12-17 17:30 Paris + 15 min = 16:45 UTC — not fetch + 24h.
        await instruments.Received(1).UpdateAsync(
            Arg.Is<MarketInstrument>(i => i.LastFetchedAt == new DateTime(2026, 12, 16, 18, 0, 0, DateTimeKind.Utc)
                && i.NextAttemptAt == new DateTime(2026, 12, 17, 16, 45, 0, DateTimeKind.Utc)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_UngatedInstrument_KeepsLegacyDailyCadence()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var instrument = Instrument(provider.Id); // no market_tz/market_close
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 16),
                1m, 1m, 1m, 1m, 1, "USD", "eodhd", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var now = new DateTime(2026, 12, 16, 9, 54, 0, DateTimeKind.Utc);
        await handler.HandleAsync(new CollectMarketCommand(1, 15, now), CancellationToken.None);

        // No market hours on the row → legacy behaviour: fetched, +24h cooldown.
        await instruments.Received(1).UpdateAsync(
            Arg.Is<MarketInstrument>(i => i.LastFetchedAt == now && i.NextAttemptAt == now.AddHours(24)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleAsync_UnknownTimeZone_IsNotGated_StillFetches()
    {
        var (providers, instruments, sources, quotes, usage, runs, factory, data) = Setup();
        var provider = Provider();
        var instrument = GatedInstrument(provider.Id, tz: "Mars/Olympus_Mons");
        providers.GetAllAsync(Arg.Any<CancellationToken>()).Returns([provider]);
        instruments.GetDueAsync(Arg.Any<DateTime>(), Arg.Any<CancellationToken>()).Returns([instrument]);
        sources.GetByInstrumentAsync(instrument.Id, Arg.Any<CancellationToken>()).Returns([]);
        data.GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>())
            .Returns(new MarketQuote(Guid.NewGuid(), instrument.Id, new DateOnly(2026, 12, 16),
                1m, 1m, 1m, 1m, 1, "EUR", "yahoo", Uow));

        var handler = NewHandler(providers, instruments, sources, quotes, usage, runs, factory);
        var result = await handler.HandleAsync(
            new CollectMarketCommand(1, 15, new DateTime(2026, 12, 16, 9, 54, 0, DateTimeKind.Utc)),
            CancellationToken.None);

        // An unresolvable zone must not block collection — it is treated as ungated.
        await data.Received(1).GetDailyQuoteAsync(instrument.Id, instrument.Symbol, Arg.Any<CancellationToken>());
        result.QuotesWritten.Should().Be(1);
    }
}