using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetJournal.Market.Core;
using NetJournal.Market.Worker;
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
    // Run-mode switch (decision #2), worker half: this process only ever runs a pipeline.
    //   Market:RunMode=collect|articles|backfill → build host, run the pipeline ONCE, exit with
    //     a code (K8s CronJob). There is no api branch here any more — that lives in
    //     NetJournal.Market. The default is `collect` so a bare `docker run` harvests quotes.
    var runMode = (Environment.GetEnvironmentVariable("MARKET__RUNMODE")
        ?? new ConfigurationBuilder().AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build()["Market:RunMode"]
        ?? "collect").Trim().ToLowerInvariant();

    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSerilog();
    builder.Services.AddMarketCore(builder.Configuration, builder.Environment);

    // One worker per pipeline: `collect` harvests quotes, `articles` writes drafts,
    // `backfill` loads history once.
    if (runMode == "articles")
        builder.Services.AddHostedService<MarketArticlesWorker>();
    else if (runMode == "backfill")
        builder.Services.AddHostedService<MarketBackfillWorker>();
    else
        builder.Services.AddHostedService<MarketCollectWorker>();

    var host = builder.Build();
    await host.RunAsync();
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