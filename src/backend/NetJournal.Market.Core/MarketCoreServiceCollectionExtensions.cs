using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Infrastructure.Llm;
using NetJournal.Market.Infrastructure.Market;
using NetJournal.Market.Infrastructure.News;
using NetJournal.Market.Infrastructure.Repositories;
using NetJournal.Shared;
using NetJournal.Shared.Infrastructure.News;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Market.Core;

/// <summary>
/// Everything the Market workloads share: the repositories, the provider factory, the news
/// fallback, the article writer/regenerator, the CQRS handlers and the RabbitMQ endpoint.
/// The API and the Worker both call this; the API hands the SignalR consumer in through
/// <c>configureBus</c> (see <c>NetJournal.Market.Program</c>).
/// </summary>
public static class MarketCoreServiceCollectionExtensions
{
    public static IServiceCollection AddMarketCore(
        this IServiceCollection services, IConfiguration config, IHostEnvironment env,
        Action<IBusRegistrationConfigurator>? configureBus = null,
        Action<IRabbitMqBusFactoryConfigurator, IBusRegistrationContext>? configureEndpoints = null)
    {
        var postgresConnStr = config.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(postgresConnStr))
            postgresConnStr = env.IsDevelopment()
                ? "Host=localhost;Port=5432;Database=netjournal;Username=postgres;Password=postgres"
                : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");

        services.AddSingleton<IMarketProviderRepository>(_ => new PostgresMarketProviderRepository(postgresConnStr));
        services.AddSingleton<IMarketInstrumentRepository>(_ => new PostgresMarketInstrumentRepository(postgresConnStr));
        services.AddSingleton<IMarketInstrumentSourceRepository>(_ => new PostgresMarketInstrumentSourceRepository(postgresConnStr));
        services.AddSingleton<IMarketProviderUsageRepository>(_ => new PostgresMarketProviderUsageRepository(postgresConnStr));
        services.AddSingleton<IMarketQuoteRepository>(_ => new PostgresMarketQuoteRepository(postgresConnStr));
        services.AddSingleton<IMarketRunRepository>(_ => new PostgresMarketRunRepository(postgresConnStr));
        services.AddSingleton<IMarketArticleRepository>(_ => new PostgresMarketArticleRepository(postgresConnStr));

        services.AddSingleton<IMarketDataProviderFactory, MarketDataProviderFactory>();

        // Articles pipeline: news headlines come from the shared articles table through the
        // house abstraction (rule I1), and the LLM sits behind its own wrapper.
        services.AddSingleton<IArticleQuery>(_ => new PostgresArticleRepository(postgresConnStr));
        services.AddSingleton<IMarketArticleWriter, LlmArticleWriter>();

        // External news fallback for when the local corpus explains nothing. Behind INewsSource so
        // the handler never touches GDELT directly (rule I1).
        services.AddHttpClient<INewsSource, GdeltNewsSource>();

        // Regeneration is no longer an in-process fire-and-forget: the command handler publishes a
        // MarketArticleRequested and the article consumers do the pass, so there is nothing left
        // here to register.

        // Handlers live in this assembly now (they used to sit in the Market project), so CQRS
        // must be pointed here — AddCQRS scans exactly one assembly and does not walk references.
        services.AddCQRS(typeof(MarketCoreServiceCollectionExtensions).Assembly);

        // Per-command timing (collect / backfill / regenerate). Same key as everywhere else and
        // optional: an absent OpenSearch URL leaves the chain walk running as it did before.
        services.AddTelemetry(config.GetConnectionString("OpenSearch"));

        AddRabbitMq(config, env, services, configureBus, configureEndpoints);

        return services;
    }

    /// <summary>
    /// The broker leg. MassTransit allows exactly one <c>AddMassTransit</c> per container, so the
    /// API's SignalR consumer and the article consumers are both handed in through
    /// <c>configureBus</c> rather than registered by a second call — the SignalR consumer holds the
    /// hub and lives in the web project, which Core cannot reference. Same key and same Development
    /// fallback as the Annotator and Search — ConnectionStrings:RabbitMQ.
    /// <para>
    /// <c>configureEndpoints</c> exists because the receive endpoint has to be named and throttled
    /// by the host that owns the consumers: the Annotator and the article consumers each pin
    /// <c>ConcurrentMessageLimit = 1</c>, since one local model cannot serve parallel full-text
    /// generations. N hosts give N slots in aggregate, which is how throughput scales.
    /// </para>
    /// </summary>
    private static void AddRabbitMq(
        IConfiguration config, IHostEnvironment env, IServiceCollection services,
        Action<IBusRegistrationConfigurator>? configureBus,
        Action<IRabbitMqBusFactoryConfigurator, IBusRegistrationContext>? configureEndpoints)
    {
        var rabbitConnStr = config.GetConnectionString("RabbitMQ");
        if (string.IsNullOrWhiteSpace(rabbitConnStr))
            rabbitConnStr = env.IsDevelopment()
                ? "amqp://guest:guest@localhost:5672/"
                : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");

        services.AddMassTransit(x =>
        {
            configureBus?.Invoke(x);
            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.Host(rabbitConnStr);
                configureEndpoints?.Invoke(cfg, context);
            });
        });
    }
}