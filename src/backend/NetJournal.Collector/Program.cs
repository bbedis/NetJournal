using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure;
using NetJournal.Collector.Infrastructure.Messaging;
using NetJournal.Shared.Infrastructure.Messaging;
using NetJournal.Collector.Infrastructure.Repositories;
using NetJournal.Shared.Infrastructure.Repositories;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Worker;
using NetJournal.Shared;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .Build())
    .CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSerilog();
    builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

    builder.Services.AddSingleton<IArticleRepository, PostgresArticleRepository>(
        sp => new PostgresArticleRepository(
            sp.GetRequiredService<IConfiguration>().GetConnectionString("Postgres") ?? throw new InvalidOperationException("Postgres connection string not configured")));

    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ")
        ?? "amqp://guest:guest@localhost:5672/";
    builder.Services.AddSingleton<IRabbitMqPublisher>(sp =>
    {
        var p = new RabbitMqPublisher(rabbitMqConnStr);
        p.InitializeAsync().GetAwaiter().GetResult();
        return (IRabbitMqPublisher)p;
    });

    var sources = builder.Configuration.GetSection("Collector:Sources").Get<List<SourceConfig>>() ?? [];
    foreach (var source in sources)
    {
        ISourceReader reader = source.Type.ToLowerInvariant() switch
        {
            "rss" => new RssReader(source.Url, source.Name, source),
            "api" => new ApiReader(source.Url, source.Name, source),
            "scraper" => new Scraper(source.Url, source.Name, source),
            _ => throw new ArgumentException($"Unknown source type: {source.Type}")
        };
        builder.Services.AddSingleton<ISourceReader>(reader);
    }

    builder.Services.AddSingleton<ICommandHandler<CollectArticlesCommand, CollectResult>, CollectArticlesHandler>();
    builder.Services.AddHostedService<CollectWorker>();
    builder.Services.AddSingleton<IDispatcher, Dispatcher>();

    var host = builder.Build();
    await host.RunAsync();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
