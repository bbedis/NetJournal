using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Annotator.Infrastructure.Messaging;
using NetJournal.Annotator.Infrastructure.Repositories;
using NetJournal.Annotator.Worker;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
using NetJournal.Shared.Infrastructure.Messaging;
using NetJournal.Shared.Infrastructure.Repositories;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .Build())
    .CreateLogger();

Dapper.SqlMapper.AddTypeHandler(new NetJournal.Annotator.Infrastructure.Repositories.JsonbTypeHandler<NetJournal.Shared.Domain.Entities.EntityMetadata>());

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSerilog();
    builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

    // Postgres
    builder.Services.AddSingleton<AnnotatorPostgresRepository>(
        sp => new AnnotatorPostgresRepository(
            sp.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("Postgres connection string not configured")));
    builder.Services.AddSingleton<IArticleRepository>(sp => sp.GetRequiredService<AnnotatorPostgresRepository>());

    // Ollama
    builder.Services.AddHttpClient("ollama", client =>
    {
        var endpoint = builder.Configuration["Ollama:Endpoint"] ?? "http://localhost:11434/v1";
        client.BaseAddress = new Uri(endpoint);
    });
    builder.Services.AddSingleton<IOllamaClient, OllamaClient>();

    // RabbitMQ publisher
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ")
        ?? "amqp://guest:guest@localhost:5672/";
    builder.Services.AddSingleton<IRabbitMqPublisher>(sp =>
    {
        var p = new NetJournal.Collector.Infrastructure.Messaging.RabbitMqPublisher(rabbitMqConnStr);
        p.InitializeAsync().GetAwaiter().GetResult();
        return (IRabbitMqPublisher)p;
    });

    // Handler + consumer
    builder.Services.AddSingleton<ICommandHandler<AnnotateCommand, AnnotateResult>, AnnotateHandler>();
    builder.Services.AddSingleton<AnnotateConsumer>();
    builder.Services.AddHostedService<AnnotateWorker>();
    builder.Services.AddSingleton<IDispatcher, Dispatcher>();

    builder.Services.AddExceptionHandler<CustomExeptionHandler>();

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
