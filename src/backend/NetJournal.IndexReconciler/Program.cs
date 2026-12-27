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

    // No broker leg: this worker neither publishes nor consumes. It reads Postgres, asks
    // OpenSearch, and writes the missing document back from the row's own metadata.
    builder.Services.AddHostedService<NetJournal.IndexReconciler.Worker.ReconcileWorker>();

    // Both of its dependencies, and nothing else — this worker has no broker leg at all.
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