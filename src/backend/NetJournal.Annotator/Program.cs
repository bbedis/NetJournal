using MassTransit;
using NetJournal.Annotator.Application;
using NetJournal.Annotator.Infrastructure.LLM;
using NetJournal.Annotator.Infrastructure.Messaging;
using NetJournal.Annotator.Infrastructure.Repositories;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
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

    // LLM Client
    builder.Services.AddSingleton<ILlmClient, LlmClient>();

    // MassTransit RabbitMQ
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ")
        ?? (builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured"));
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<AnnotateConsumer>();
        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(rabbitMqConnStr);
            cfg.ConfigureEndpoints(context);
        });
    });

    // CQRS
    builder.Services.AddCQRS(typeof(Program).Assembly);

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
