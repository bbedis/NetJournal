using MassTransit;
using Microsoft.AspNetCore.Builder;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Collector.Infrastructure;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Worker;
using NetJournal.Shared;
using NetJournal.Shared.Infrastructure.Health;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Shared.Infrastructure.Logging;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteLogsToOpenSearch(Environment.GetEnvironmentVariable("ConnectionStrings__OpenSearch"))
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .Build())
    .CreateLogger();

try
{
    // WebApplication rather than Host: the cycle loop is unchanged, but the process now also
    // serves /health so the compose healthcheck can reach it. Telemetry leaves over OTLP, which
    // needs no listening port — there is no /metrics to scrape any more.
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddSerilog();
    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres");
    if (string.IsNullOrWhiteSpace(postgresConnStr))
        postgresConnStr = builder.Environment.IsDevelopment()
            ? "Host=localhost;Port=5432;Database=netjournal;Username=postgres;Password=postgres"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");
    builder.Services.AddSingleton<IArticleRepository, PostgresArticleRepository>(
        _ => new PostgresArticleRepository(postgresConnStr));
    // Per-source conditional-GET cache (ETag / Last-Modified / 429 cooldown). Shared across
    // collector replicas so a stored cooldown and a stored validator apply cluster-wide.
    builder.Services.AddSingleton<ISourceCacheRepository, SourceCacheRepository>(
        _ => new SourceCacheRepository(postgresConnStr));

    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ");
    if (string.IsNullOrWhiteSpace(rabbitMqConnStr))
        rabbitMqConnStr = builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");
    // Readiness gate: the worker publishes a BusReadyProbe and waits until the
    // BusReadyConsumer round-trips it through RabbitMQ, proving the publish path is
    // live before the first collection cycle (so the first batch's ArticleCollected
    // messages are not lost in the startup connect window).
    builder.Services.AddSingleton<NetJournal.Collector.Application.Messaging.IBusReadyGate,
        NetJournal.Collector.Application.Messaging.BusReadyGate>();
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<NetJournal.Collector.Infrastructure.Messaging.BusReadyConsumer>();
        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(rabbitMqConnStr);
            cfg.ConfigureEndpoints(context);
        });
    });

    builder.Services.AddSingleton<ISourceReaderBuilder, RssReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderBuilder, ApiReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderBuilder, ScraperReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderBuilder, NewsReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderFactory, SourceReaderFactory>();
    // The source list and the provider registry live in the database, not in Collector:Sources:
    // one list instead of a running config and a manifest that drift apart, and one quota counter
    // for a key that both Market and the Collector can spend. Read per cycle, so a source disabled
    // in the registry stops being fetched without a restart.
    builder.Services.AddSingleton<ICollectorSourceRepository, PostgresCollectorSourceRepository>(
        _ => new PostgresCollectorSourceRepository(postgresConnStr));
    builder.Services.AddSingleton<IMarketProviderRepository, PostgresMarketProviderRepository>(
        _ => new PostgresMarketProviderRepository(postgresConnStr));
    // The SHARED usage counter. The same table Market increments, so a key both services spend is
    // spent from one daily allowance — which is the whole point of sharing the registry.
    builder.Services.AddSingleton<IMarketProviderUsageRepository, PostgresMarketProviderUsageRepository>(
        _ => new PostgresMarketProviderUsageRepository(postgresConnStr));

    builder.Services.AddCQRS(typeof(Program).Assembly);
    // Pipeline + per-source timing into OpenSearch. Collector never needed an OpenSearch endpoint
    // before — it writes articles to Postgres and publishes. The URL is optional here: absent means
    // timing is off and the cycle runs exactly as it did, which is why this does not throw the way
    // the Postgres and RabbitMQ strings above do.
    builder.Services.AddTelemetry(builder.Configuration.GetConnectionString("OpenSearch"));
    builder.Services.AddHostedService<CollectWorker>();

    // Postgres and OpenSearch are the two the cycle genuinely needs. RabbitMQ is not probed:
    // MassTransit exposes no connectivity surface I could verify, and a probe I cannot confirm
    // is worse than a gap that is named.
    builder.Services.AddNetJournalHealthChecks(
        postgresConnStr, builder.Configuration.GetConnectionString("OpenSearch"));

    // OTLP: this process emits; the collector decides where telemetry lands.
    builder.AddNetJournalTelemetry();

    var app = builder.Build();
    app.MapNetJournalObservability();
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}
