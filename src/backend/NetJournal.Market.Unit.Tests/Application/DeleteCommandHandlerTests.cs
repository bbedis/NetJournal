using FluentAssertions;
using NetJournal.Market.Application;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NSubstitute;

namespace NetJournal.Market.Unit.Tests.Application;

// The admin delete path. Both tables are referenced by a plain FK with no ON DELETE, so an
// unguarded delete reaches Postgres and comes back as a 500 nobody can read; the handler has to
// name the rows that block it instead.
public class DeleteCommandHandlerTests
{
    private static MarketProvider Provider(Guid id)
        => new(id, "eodhd", "https://eodhd.com", null, null, null, null, true);

    private static MarketInstrument Instrument(Guid id, Guid providerId)
        => new(id, "MC.PA", "LVMH", "stock", "Europe", "FR", "EUR", providerId, "daily", true);

    private static MarketQuote Quote(Guid id, Guid instrumentId)
        => new(id, instrumentId, new DateOnly(2026, 12, 17), null, null, null, 6050.5m,
            1_234_567L, "EUR", "eodhd", new DateTime(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task DeleteProvider_RemovesItWhenNoInstrumentReferencesIt()
    {
        var id = Guid.NewGuid();
        var providers = Substitute.For<IMarketProviderRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        providers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Provider(id));
        instruments.GetByProviderAsync(id, Arg.Any<CancellationToken>())
            .Returns([]);

        var result = await new DeleteProviderCommandHandler(providers, instruments)
            .HandleAsync(new DeleteProviderCommand(id), CancellationToken.None);

        result.Should().BeTrue();
        await providers.Received(1).DeleteAsync(id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteProvider_IsRejected_WhenInstrumentsStillUseIt()
    {
        var id = Guid.NewGuid();
        var providers = Substitute.For<IMarketProviderRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        providers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Provider(id));
        instruments.GetByProviderAsync(id, Arg.Any<CancellationToken>())
            .Returns([Instrument(Guid.NewGuid(), id), Instrument(Guid.NewGuid(), id)]);

        var act = async () => await new DeleteProviderCommandHandler(providers, instruments)
            .HandleAsync(new DeleteProviderCommand(id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>()
            .WithMessage("*2 instrument(s)*");
        await providers.DidNotReceive().DeleteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteProvider_ThrowsNotFound_WhenTheIdIsUnknown()
    {
        var id = Guid.NewGuid();
        var providers = Substitute.For<IMarketProviderRepository>();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        providers.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns((MarketProvider?)null);

        var act = async () => await new DeleteProviderCommandHandler(providers, instruments)
            .HandleAsync(new DeleteProviderCommand(id), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task DeleteInstrument_RemovesItWhenNoQuoteWasCollected()
    {
        var id = Guid.NewGuid();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        var quotes = Substitute.For<IMarketQuoteRepository>();
        instruments.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Instrument(id, Guid.NewGuid()));
        quotes.GetByInstrumentAsync(id, Arg.Any<CancellationToken>()).Returns([]);

        var result = await new DeleteInstrumentCommandHandler(instruments, quotes)
            .HandleAsync(new DeleteInstrumentCommand(id), CancellationToken.None);

        result.Should().BeTrue();
        await instruments.Received(1).DeleteAsync(id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteInstrument_IsRejected_WhenCollectedHistoryExists()
    {
        var id = Guid.NewGuid();
        var instruments = Substitute.For<IMarketInstrumentRepository>();
        var quotes = Substitute.For<IMarketQuoteRepository>();
        instruments.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Instrument(id, Guid.NewGuid()));
        quotes.GetByInstrumentAsync(id, Arg.Any<CancellationToken>()).Returns([Quote(Guid.NewGuid(), id)]);

        var act = async () => await new DeleteInstrumentCommandHandler(instruments, quotes)
            .HandleAsync(new DeleteInstrumentCommand(id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>()
            .WithMessage("*1 collected quote(s)*");
        await instruments.DidNotReceive().DeleteAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }
}