using FluentValidation;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using MassTransit;
using NetJournal.Search.Application;
using NetJournal.Search.Infrastructure.Messaging;
using NetJournal.Search.Infrastructure.OpenSearch;
using NetJournal.Search.Validators;
using NetJournal.Shared;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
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

    // OpenSearch — IOptions pattern
    var osUrl = builder.Configuration.GetConnectionString("OpenSearch")
        ?? (builder.Environment.IsDevelopment()
            ? "http://localhost:9200"
            : throw new InvalidOperationException("ConnectionStrings:OpenSearch is not configured"));
    var osIndexName = builder.Configuration["OpenSearch:IndexName"] ?? "netjournal-articles";
    builder.Services.Configure<SearchOptions>(opt => opt.IndexName = osIndexName);
    builder.Services.AddSingleton<ISearchRepository>(sp =>
        new SearchRepository(
            sp.GetRequiredService<IOptions<SearchOptions>>(),
            osUrl));

    // Postgres
    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres")
        ?? (builder.Environment.IsDevelopment()
            ? "Host=localhost;Database=netjournal;Username=netjournal;Password=netjournal"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured"));
    builder.Services.AddSingleton<IArticleRepository>(sp =>
        new PostgresArticleRepository(postgresConnStr));

    // MassTransit RabbitMQ
    var rabbitMqConnStr = builder.Configuration.GetConnectionString("RabbitMQ")
        ?? (builder.Environment.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured"));
    builder.Services.AddMassTransit(x =>
    {
        x.AddConsumer<IndexerConsumer>();
        x.UsingRabbitMq((context, cfg) =>
        {
            cfg.Host(rabbitMqConnStr);
            cfg.ConfigureEndpoints(context);
        });
    });

    // CORS
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
    builder.Services.AddCors(opt =>
        opt.AddPolicy("CorsPolicy", policy =>
        {
            if (allowedOrigins.Length > 0)
            {
                policy.WithOrigins(allowedOrigins)
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            }
        }));

    // CQRS
    builder.Services.AddCQRS(typeof(Program).Assembly);

    // Validation
    builder.Services.AddValidatorsFromAssembly(typeof(SearchQueryValidator).Assembly);

    // Exception handler
    builder.Services.AddExceptionHandler<CustomExeptionHandler>();

    var app = builder.Build();

    app.UseExceptionHandler();
    app.UseCors("CorsPolicy");

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.UseSwagger();
        app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "NetJournal Search API v1"));
    }

    app.UseHttpsRedirection();

    // Domain endpoint
    app.MapGet("/", () => "NetJournal Search API v1 - Running");

    // GET /api/articles - paginated list with query params
    app.MapGet("/api/articles", async (
        [AsParameters] GetArticlesRequest request,
        IDispatcher dispatcher,
        CancellationToken ct) =>
    {
        var query = new GetAllArticlesQuery(
            request.Query, request.Companies, request.Persons, request.Countries, request.Cities,
            request.Events, request.Tags, request.FromDate, request.ToDate, request.Page, request.PageSize);
        var result = await dispatcher.QueryAsync(query, ct);
        return Results.Ok(new { items = result.Items, total = result.Total, page = result.Page, pageSize = result.PageSize });
    }).AddEndpointFilter<ValidationFilter<GetArticlesRequest>>();

    // GET /api/articles/{id:guid} - single article
    app.MapGet("/api/articles/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var article = await dispatcher.QueryAsync(new GetArticleByIdQuery(id), ct);
        if (article is null)
            return Results.NotFound(new { message = "Article non trouvé." });
        return Results.Ok(article);
    });

    // POST /api/articles/search - full search with filters
    app.MapPost("/api/articles/search", async (ArticleSearchRequest request, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var query = new ArticleSearchQuery(
            request.Query, request.Companies, request.Persons, request.Countries, request.Cities,
            request.Events, request.Tags, request.FromDate, request.ToDate, request.Page, request.PageSize);
        var result = await dispatcher.QueryAsync(query, ct);
        return Results.Ok(new
        {
            hits = result.Hits,
            total = result.Total,
            facets = result.Facets
        });
    }).AddEndpointFilter<ValidationFilter<ArticleSearchRequest>>();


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
