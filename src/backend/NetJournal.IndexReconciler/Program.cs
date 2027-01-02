using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Options;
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
    // WebApplication rather than Host: the reconcile pass is unchanged, but the process now also
    // serves /health so the compose healthcheck can reach it. Telemetry leaves over OTLP, which
    // needs no listening port — there is no /metrics to scrape any more.
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddSerilog();

    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres");
    if (string.IsNullOrWhiteSpace(postgresConnStr))
        postgresConnStr = builder.Environment.IsDevelopment()
            ? "Host=localhost;Port=5432;Database=netjournal;Username=postgres;Password=postgres"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");
    builder.Services.AddSingleton<IArticleRepository>(
        _ => new PostgresArticleRepository(postgresConnStr));

    // OpenSearch behind its house abstraction (rule I1) — never OpenSearch.Client here.
    // Same wiring as the Indexer: IOptions for the index name, url from the connection string.
    var osUrl = builder.Configuration.GetConnectionString("OpenSearch");
    if (string.IsNullOrWhiteSpace(osUrl))
        osUrl = builder.Environment.IsDevelopment()
            ? "http://localhost:9200"
            : throw new InvalidOperationException("ConnectionStrings:OpenSearch is not configured");
    var osIndexName = builder.Configuration["OpenSearch:IndexName"] ?? "netjournal-articles";
    builder.Services.Configure<SearchOptions>(opt => opt.IndexName = osIndexName);
    builder.Services.AddSingleton<ISearchRepository>(sp =>
        new SearchRepository(sp.GetRequiredService<IOptions<SearchOptions>>(), osUrl));

    // Publish-only broker leg, no AddConsumer — the exact shape Annotator.Retry already runs. The
    // worker consumes nothing; it only re-fires the batch completion check after repairing a row.
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ");
    if (string.IsNullOrWhiteSpace(rabbitMqConnStr))
        rabbitMqConnStr = builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");
    builder.Services.AddMassTransit(x => x.UsingRabbitMq((context, cfg) => cfg.Host(rabbitMqConnStr)));

    builder.Services.AddHostedService<NetJournal.IndexReconciler.Worker.ReconcileWorker>();

    // The two dependencies this worker probes: Postgres and OpenSearch. RabbitMQ is not probed —
    // MassTransit exposes no connectivity surface I could verify, and an unverified probe is
    // worse than a named gap.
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