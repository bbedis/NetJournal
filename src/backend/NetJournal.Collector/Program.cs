using MassTransit;
using NetJournal.Collector.Application.Commands;
using NetJournal.Collector.Application.Handlers;
using NetJournal.Collector.Domain.ValueObjects;
using NetJournal.Collector.Infrastructure;
using NetJournal.Collector.Infrastructure.Sources;
using NetJournal.Collector.Worker;
using NetJournal.Shared;
using NetJournal.Shared.Infrastructure.Repositories;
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
        ?? (builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured"));
    builder.Services.AddMassTransit(x =>
    {
        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(rabbitMqConnStr);
        });
    });

    builder.Services.AddSingleton<ISourceReaderBuilder, RssReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderBuilder, ApiReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderBuilder, ScraperReaderBuilder>();
    builder.Services.AddSingleton<ISourceReaderFactory, SourceReaderFactory>();
    var sources = builder.Configuration.GetSection("Collector:Sources").Get<List<SourceConfig>>() ?? [];
    foreach (var source in sources)
    {
        builder.Services.AddSingleton<ISourceReader>(sp =>
            sp.GetRequiredService<ISourceReaderFactory>().Create(source));
    }

    builder.Services.AddCQRS(typeof(Program).Assembly);
    builder.Services.AddHostedService<CollectWorker>();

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
