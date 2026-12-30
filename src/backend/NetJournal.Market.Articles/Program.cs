using MassTransit;
using Microsoft.AspNetCore.Builder;
using NetJournal.Market.Articles.Infrastructure.Messaging;
using NetJournal.Market.Core;
using NetJournal.Shared.Infrastructure.Health;
using NetJournal.Shared.Infrastructure.Logging;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteLogsToOpenSearch(Environment.GetEnvironmentVariable("ConnectionStrings__OpenSearch"))
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json", optional: true)
        .AddEnvironmentVariables()
        .Build())
    .CreateLogger();

try
{
    // The article consumers — the market half of the annotation shape. This process never writes
    // an article itself on a schedule: the daily pass and the admin console both publish a
    // MarketArticleRequested, and N instances of this host pull from one queue.
    //
    // WebApplication rather than Host, as in the Annotator and Market.Worker: the consumer is
    // unchanged, but the process serves /health so the compose healthcheck can reach it.
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddSerilog();

    // Everything the market workloads share — repositories, the LLM writer, the news fallback —
    // comes from Core. The consumer is registered here and nowhere else, so the API and the
    // one-shot worker never open this endpoint.
    builder.Services.AddMarketCore(
        builder.Configuration,
        builder.Environment,
        configureBus: x => x.AddConsumer<MarketArticleConsumer>(),
        configureEndpoints: (cfg, context) => cfg.ReceiveEndpoint("market-articles", e =>
            // Serialize LLM calls, for the reason the Annotator pins the same limit: one local
            // model cannot serve parallel full-article generations. Per HOST, not per cluster —
            // two instances give two slots in aggregate, which is how this scales.
            e.ConfigureConsumer<MarketArticleConsumer>(context, c => c.ConcurrentMessageLimit = 1)));

    builder.Services.AddNetJournalHealthChecks(
        builder.Configuration.GetConnectionString("Postgres"),
        builder.Configuration.GetConnectionString("OpenSearch"));

    // OTLP: this process emits; the collector decides where telemetry lands.
    builder.AddNetJournalTelemetry();

    var app = builder.Build();
    app.MapNetJournalObservability();
    await app.RunAsync();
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