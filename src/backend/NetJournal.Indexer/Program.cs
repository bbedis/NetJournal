using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Options;
using NetJournal.Indexer.Infrastructure.Messaging;
using NetJournal.Shared.Application;
using NetJournal.Shared.Infrastructure.Health;
using NetJournal.Shared.Infrastructure.OpenSearch;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Shared.Infrastructure.Logging;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteLogsToOpenSearch(Environment.GetEnvironmentVariable("ConnectionStrings__OpenSearch"))
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .AddEnvironmentVariables()
        .Build())
    .CreateLogger();

try
{
    // WebApplication rather than Host: the worker keeps its BackgroundService/MassTransit shape,
    // but now also serves /health and /metrics so Prometheus and the compose healthcheck can
    // reach it. The aspnet:10.0 base image already carries the ASP.NET Core runtime.
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddSerilog();

    // Postgres via the Shared repository wrapper — the consumer reloads the annotated row by id.
    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres");
    if (string.IsNullOrWhiteSpace(postgresConnStr))
        postgresConnStr = builder.Environment.IsDevelopment()
            ? "Host=localhost;Port=5432;Database=netjournal;Username=postgres;Password=postgres"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");
    builder.Services.AddSingleton<IArticleRepository>(
        _ => new PostgresArticleRepository(postgresConnStr));

    // OpenSearch — IOptions pattern, same wiring the Search API used to carry.
    var osUrl = builder.Configuration.GetConnectionString("OpenSearch");
    if (string.IsNullOrWhiteSpace(osUrl))
        osUrl = builder.Environment.IsDevelopment()
            ? "http://localhost:9200"
            : throw new InvalidOperationException("ConnectionStrings:OpenSearch is not configured");
    var osIndexName = builder.Configuration["OpenSearch:IndexName"] ?? "netjournal-articles";
    builder.Services.Configure<SearchOptions>(opt => opt.IndexName = osIndexName);
    builder.Services.AddSingleton<ISearchRepository>(sp =>
        new SearchRepository(
            sp.GetRequiredService<IOptions<SearchOptions>>(),
            osUrl));

    // MassTransit RabbitMQ — consumes annotator.done and indexes the article.
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ");
    if (string.IsNullOrWhiteSpace(rabbitMqConnStr))
        rabbitMqConnStr = builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<IndexerConsumer>();
        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(rabbitMqConnStr);
            // ConfigureEndpoints keeps the queue name the Search API used to declare, so a
            // message already sitting on the old queue is still picked up after the split.
            cfg.ConfigureEndpoints(context);
        });
    });

    // The two dependencies this worker actually has: Postgres (the consumer reloads the row by
    // id) and OpenSearch (where it writes). RabbitMQ is not probed — MassTransit exposes no
    // connectivity surface I could verify, and an unverified probe is worse than a named gap.
    builder.Services.AddNetJournalHealthChecks(postgresConnStr, osUrl);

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