using FluentValidation;
using Microsoft.AspNetCore.OpenApi;
using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.Messaging;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Search.Validators;
using NetJournal.Search.Worker;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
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

try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();
    builder.Services.AddSerilog();
    builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: true);

    // OpenSearch
    var osUrl = builder.Configuration.GetConnectionString("OpenSearch") ?? "http://localhost:9200";
    var osIndexName = builder.Configuration["OpenSearch:IndexName"] ?? "netjournal-articles";
    builder.Services.AddSingleton<ISearchRepository>(_ => new SearchRepository(
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:OpenSearch"] = osUrl,
                ["OpenSearch:IndexName"] = osIndexName
            })
            .Build()));

    // Postgres
    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres")
        ?? "Host=localhost;Database=netjournal;Username=netjournal;Password=netjournal";
    builder.Services.AddSingleton<IArticleRepository>(sp =>
        new PostgresArticleRepository(postgresConnStr));

    // RabbitMQ bus
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ")
        ?? "amqp://guest:guest@localhost:5672/";
    builder.Services.AddSingleton<IMessageBus>(_ => new RabbitMqBus(rabbitMqConnStr));

    // Handlers + consumer
    builder.Services.AddSingleton<IndexerConsumer>();
    builder.Services.AddHostedService<IndexerWorker>();
    builder.Services.AddSingleton<IQueryHandler<ArticleSearchQuery, SearchResult>, SearchQueryHandler>();
    builder.Services.AddSingleton<IQueryHandler<GetArticleByIdQuery, Article?>, GetArticleByIdQueryHandler>();
    builder.Services.AddSingleton<IQueryHandler<GetAllArticlesQuery, PaginatedResult<Article>>, GetAllArticlesQueryHandler>();
    builder.Services.AddSingleton<IDispatcher, Dispatcher>();

    // Validation
    builder.Services.AddValidatorsFromAssembly(typeof(SearchQueryValidator).Assembly);

    // Exception handler
    builder.Services.AddExceptionHandler<CustomExeptionHandler>();

    var app = builder.Build();

    app.UseExceptionHandler();

    if (app.Environment.IsDevelopment())
        app.MapOpenApi();

    app.UseHttpsRedirection();

    // Domain endpoint
    app.MapGet("/", () => "NetJournal Search API v1 - Running");

    // GET /api/articles - paginated list
    app.MapGet("/api/articles", async (IConfiguration config, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var page = int.Parse(config["Search:DefaultPageSize"] ?? "20");
        var result = await dispatcher.QueryAsync(
            new GetAllArticlesQuery(Page: 1, PageSize: page), ct);
        return Results.Ok(new
        {
            items = result.Items,
            total = result.Total,
            page = result.Page,
            pageSize = result.PageSize
        });
    });

    // GET /api/articles/{id:guid} - single article
    app.MapGet("/api/articles/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var article = await dispatcher.QueryAsync(new GetArticleByIdQuery(id), ct);
        if (article is null)
            return Results.NotFound(new { message = "Article non trouvé." });
        return Results.Ok(article);
    });

    // POST /api/articles/search - full search with filters
    app.MapPost("/api/articles/search", async (ArticleSearchQuery query, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var result = await dispatcher.QueryAsync(query, ct);
        return Results.Ok(new
        {
            hits = result.Hits,
            total = result.Total,
            facets = result.Facets
        });
    });

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program { }
