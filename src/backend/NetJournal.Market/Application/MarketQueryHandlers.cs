using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;

namespace NetJournal.Market.Application;

// Query handlers: thin passes over the repositories (house pattern — handlers stay free of
// third-party libraries; Npgsql/Dapper live only in the Infrastructure wrappers).

public class GetProvidersQueryHandler(IMarketProviderRepository providers)
    : IQueryHandler<GetProvidersQuery, IEnumerable<MarketProvider>>
{
    public Task<IEnumerable<MarketProvider>> HandleAsync(GetProvidersQuery query, CancellationToken ct)
        => providers.GetAllAsync(ct);
}

public class GetProviderByIdQueryHandler(IMarketProviderRepository providers)
    : IQueryHandler<GetProviderByIdQuery, MarketProvider?>
{
    public Task<MarketProvider?> HandleAsync(GetProviderByIdQuery query, CancellationToken ct)
        => providers.GetByIdAsync(query.Id, ct);
}

public class CreateProviderCommandHandler(IMarketProviderRepository providers)
    : ICommandHandler<CreateProviderCommand, MarketProvider>
{
    public async Task<MarketProvider> HandleAsync(CreateProviderCommand command, CancellationToken ct)
    {
        var provider = new MarketProvider(
            Guid.NewGuid(), command.Name, command.BaseUrl, command.AuthHeader,
            command.RatePerMin, command.RatePerDay, command.RatePerMonth, command.Enabled);
        await providers.InsertAsync(provider, ct);
        return provider;
    }
}

public class UpdateProviderCommandHandler(IMarketProviderRepository providers)
    : ICommandHandler<UpdateProviderCommand, MarketProvider>
{
    public async Task<MarketProvider> HandleAsync(UpdateProviderCommand command, CancellationToken ct)
    {
        var provider = new MarketProvider(
            command.Id, command.Name, command.BaseUrl, command.AuthHeader,
            command.RatePerMin, command.RatePerDay, command.RatePerMonth, command.Enabled);
        await providers.UpdateAsync(provider, ct);
        return provider;
    }
}

public class DeleteProviderCommandHandler(IMarketProviderRepository providers)
    : ICommandHandler<DeleteProviderCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteProviderCommand command, CancellationToken ct)
    {
        var existing = await providers.GetByIdAsync(command.Id, ct)
            ?? throw new NotFoundException($"Provider {command.Id} not found.");
        await providers.DeleteAsync(command.Id, ct);
        return true;
    }
}

public class GetInstrumentsQueryHandler(IMarketInstrumentRepository instruments)
    : IQueryHandler<GetInstrumentsQuery, IEnumerable<MarketInstrument>>
{
    public Task<IEnumerable<MarketInstrument>> HandleAsync(GetInstrumentsQuery query, CancellationToken ct)
        => instruments.GetAllAsync(ct);
}

public class GetInstrumentByIdQueryHandler(IMarketInstrumentRepository instruments)
    : IQueryHandler<GetInstrumentByIdQuery, MarketInstrument?>
{
    public Task<MarketInstrument?> HandleAsync(GetInstrumentByIdQuery query, CancellationToken ct)
        => instruments.GetByIdAsync(query.Id, ct);
}

public class CreateInstrumentCommandHandler(IMarketInstrumentRepository instruments)
    : ICommandHandler<CreateInstrumentCommand, MarketInstrument>
{
    public async Task<MarketInstrument> HandleAsync(CreateInstrumentCommand command, CancellationToken ct)
    {
        var instrument = new MarketInstrument(
            Guid.NewGuid(), command.Symbol, command.Name, command.Kind,
            command.Continent, command.Country, command.Currency,
            command.ProviderId, command.FetchFrequency, command.Enabled);
        await instruments.InsertAsync(instrument, ct);
        return instrument;
    }
}

public class UpdateInstrumentCommandHandler(IMarketInstrumentRepository instruments)
    : ICommandHandler<UpdateInstrumentCommand, MarketInstrument>
{
    public async Task<MarketInstrument> HandleAsync(UpdateInstrumentCommand command, CancellationToken ct)
    {
        var instrument = new MarketInstrument(
            command.Id, command.Symbol, command.Name, command.Kind,
            command.Continent, command.Country, command.Currency,
            command.ProviderId, command.FetchFrequency, command.Enabled);
        await instruments.UpdateAsync(instrument, ct);
        return instrument;
    }
}

public class DeleteInstrumentCommandHandler(IMarketInstrumentRepository instruments)
    : ICommandHandler<DeleteInstrumentCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteInstrumentCommand command, CancellationToken ct)
    {
        var existing = await instruments.GetByIdAsync(command.Id, ct)
            ?? throw new NotFoundException($"Instrument {command.Id} not found.");
        await instruments.DeleteAsync(command.Id, ct);
        return true;
    }
}

public class TestInstrumentCommandHandler(
    IMarketInstrumentRepository instruments,
    IMarketProviderRepository providers,
    IMarketDataProviderFactory providerFactory)
    : ICommandHandler<TestInstrumentCommand, MarketQuote>
{
    public async Task<MarketQuote> HandleAsync(TestInstrumentCommand command, CancellationToken ct)
    {
        var instrument = await instruments.GetByIdAsync(command.Id, ct)
            ?? throw new NotFoundException($"Instrument {command.Id} not found.");

        // The provider name is data (market_provider.name), not code — resolve it through the
        // provider repository so the factory only ever receives a registered name.
        var provider = await providers.GetByIdAsync(instrument.ProviderId, ct)
            ?? throw new NotFoundException($"Provider {instrument.ProviderId} not found.");
        var data = providerFactory.Create(provider.Name);
        return await data.GetDailyQuoteAsync(instrument.Id, instrument.Symbol, ct);
    }
}

public class GetQuotesQueryHandler(IMarketQuoteRepository quotes)
    : IQueryHandler<GetQuotesQuery, IEnumerable<MarketQuote>>
{
    public async Task<IEnumerable<MarketQuote>> HandleAsync(GetQuotesQuery query, CancellationToken ct)
    {
        var all = await quotes.GetByInstrumentAsync(query.InstrumentId, ct);
        if (query.From is { } from)
            all = all.Where(q => q.QuoteDate >= from);
        if (query.To is { } to)
            all = all.Where(q => q.QuoteDate <= to);
        return all;
    }
}

public class GetRunsQueryHandler(IMarketRunRepository runs)
    : IQueryHandler<GetRunsQuery, IEnumerable<MarketRun>>
{
    public Task<IEnumerable<MarketRun>> HandleAsync(GetRunsQuery query, CancellationToken ct)
        => runs.GetRecentAsync(50, ct);
}

public class TriggerCollectCommandHandler(IDispatcher dispatcher)
    : ICommandHandler<TriggerCollectCommand, CollectMarketResult>
{
    public Task<CollectMarketResult> HandleAsync(TriggerCollectCommand command, CancellationToken ct)
        => dispatcher.SendAsync(new CollectMarketCommand(1), ct);
}

public class GetArticlesQueryHandler(IMarketArticleRepository articles)
    : IQueryHandler<GetArticlesQuery, IEnumerable<MarketArticle>>
{
    public Task<IEnumerable<MarketArticle>> HandleAsync(GetArticlesQuery query, CancellationToken ct)
        => articles.GetAllAsync(ct);
}

public class PublishArticleCommandHandler(IMarketArticleRepository articles)
    : ICommandHandler<PublishArticleCommand, MarketArticle?>
{
    public async Task<MarketArticle?> HandleAsync(PublishArticleCommand command, CancellationToken ct)
    {
        var article = await articles.GetByIdAsync(command.Id, ct)
            ?? throw new NotFoundException($"Article {command.Id} not found.");
        await articles.SetStatusAsync(command.Id, "published", DateTime.UtcNow, ct);
        return article with { Status = "published", PublishedAt = DateTime.UtcNow };
    }
}

public class RejectArticleCommandHandler(IMarketArticleRepository articles)
    : ICommandHandler<RejectArticleCommand, MarketArticle?>
{
    public async Task<MarketArticle?> HandleAsync(RejectArticleCommand command, CancellationToken ct)
    {
        var article = await articles.GetByIdAsync(command.Id, ct)
            ?? throw new NotFoundException($"Article {command.Id} not found.");
        await articles.SetStatusAsync(command.Id, "rejected", null, ct);
        return article with { Status = "rejected" };
    }
}