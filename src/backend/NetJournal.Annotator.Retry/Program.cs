using MassTransit;
using Microsoft.AspNetCore.Builder;
using NetJournal.Shared.Infrastructure.Health;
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
    // WebApplication rather than Host: the sweep is unchanged, but the process now also serves
    // /health so the compose healthcheck can reach it. Telemetry leaves over OTLP, which needs no
    // listening port — there is no /metrics to scrape any more.
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddSerilog();

    // Postgres via Shared repository wrapper
    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres");
    if (string.IsNullOrWhiteSpace(postgresConnStr))
        postgresConnStr = builder.Environment.IsDevelopment()
            ? "Host=localhost;Port=5432;Database=netjournal;Username=postgres;Password=postgres"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");
    builder.Services.AddSingleton<IArticleRepository>(
        _ => new PostgresArticleRepository(postgresConnStr));

    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ");
    if (string.IsNullOrWhiteSpace(rabbitMqConnStr))
        rabbitMqConnStr = builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");

    // Publish-only bus: no AddConsumer and no ReceiveEndpoint. This process re-announces
    // ArticleCollected; the N annotator instances are the only consumers of that queue.
    builder.Services.AddMassTransit(x =>
    {
        x.UsingRabbitMq((context, cfg) => cfg.Host(rabbitMqConnStr));
    });

    // The one component in the stack that must NEVER be scaled past one instance: it sweeps
    // Postgres and re-publishes, so a second copy would announce every stale row twice.
    builder.Services.AddHostedService<NetJournal.Annotator.Retry.Worker.RetryAnnotateWorker>();

    // Postgres only. This service has no OpenSearch leg — it re-announces stale rows, it does not
    // index — so probing a cluster it never talks to would mark it unready for nothing.
    builder.Services.AddNetJournalHealthChecks(postgresConnStr);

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