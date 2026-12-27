using MassTransit;
using Microsoft.AspNetCore.Builder;
using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.Fetching;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Annotator.Infrastructure.Messaging;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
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
    // WebApplication rather than Host: the MassTransit consumer is unchanged, but the process now
    // also serves /health so the compose healthcheck can reach it. Telemetry leaves over OTLP,
    // which needs no listening port — there is no /metrics to scrape any more.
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

    // LLM Client
    builder.Services.AddSingleton<ILlmClient, LlmClient>();

    // Body fetcher: pulls full article text for summary-only / scraper links so the LLM annotates
    // real content instead of a truncated feed summary. A singleton HttpClient suffices — the
    // Annotator consumer runs at ConcurrentMessageLimit=1, so body fetches serialize too (polite to
    // upstream, no local-LLM contention).
    builder.Services.AddSingleton<IArticleBodyFetcher>(_ =>
    {
        var client = new HttpClient(new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NetJournal-Annotator/1.0");
        return new HtmlArticleBodyFetcher(client);
    });

    // MassTransit RabbitMQ
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ");
    if (string.IsNullOrWhiteSpace(rabbitMqConnStr))
        rabbitMqConnStr = builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<AnnotateConsumer>();
        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(rabbitMqConnStr);
            // Serialize LLM calls: a single local 20B model cannot serve parallel
            // full-article generations — concurrent calls starve past the ~100s
            // per-call timeout, every extraction degrades to empty metadata, and the
            // e2e "Business" facet gate fails. One at a time each finishes in seconds.
            // MassTransit 8.3.6 exposes this as IConsumerConfigurator.ConcurrentMessageLimit
            // (there is no SetConsumerConcurrency in this version); 1 = strictly sequential.
            // Per HOST, not per cluster: N annotator instances give N slots in aggregate, which
            // is how throughput scales — raising this on one host starves that host's model.
            cfg.ReceiveEndpoint("annotator", e =>
                e.ConfigureConsumer<AnnotateConsumer>(context, c =>
                {
                    c.ConcurrentMessageLimit = 1;
                }));
        });
    });

    // CQRS
    builder.Services.AddCQRS(typeof(Program).Assembly);
    // Per-command timing: this is what puts the LLM annotation duration on the dashboard. Optional —
    // an absent OpenSearch URL leaves the annotator running exactly as it did before.
    builder.Services.AddTelemetry(builder.Configuration.GetConnectionString("OpenSearch"));

    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<CustomExeptionHandler>();

    // Postgres (the consumer reloads the row by id) and OpenSearch (telemetry and the LLM budget
    // read from it). RabbitMQ is not probed: MassTransit exposes no connectivity surface I could
    // verify, and a probe I cannot confirm is worse than a gap that is named.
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
