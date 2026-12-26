using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using NetJournal.Search.Application;
using NetJournal.Search.Validators;
using NetJournal.Shared;
using NetJournal.Shared.Application;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
using NetJournal.Shared.Infrastructure.Health;
using NetJournal.Shared.Infrastructure.OpenSearch;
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
    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();
    builder.Services.AddSerilog();

    // Never start a production API without its server-side authentication key.
    var apiKey = builder.Configuration["Authentication:ApiKey"];
    if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(apiKey))
        throw new InvalidOperationException("Authentication:ApiKey must be configured outside Development.");

    // OpenSearch — IOptions pattern
    var osUrl = builder.Configuration.GetConnectionString("OpenSearch");
    if (string.IsNullOrWhiteSpace(osUrl))
        osUrl = builder.Environment.IsDevelopment()
            ? "http://localhost:9200"
            : throw new InvalidOperationException("ConnectionStrings:OpenSearch is not configured");
    var osIndexName = builder.Configuration["OpenSearch:IndexName"] ?? "netjournal-articles";
    builder.Services.Configure<SearchOptions>(opt => opt.IndexName = osIndexName);
    builder.Services.AddSingleton<ISearchRepository>(sp =>
        new SearchRepository(
            sp.GetRequiredService<IOptions<SearchOptions>>(),
            osUrl));

    // Postgres
    var postgresConnStr = builder.Configuration.GetConnectionString("Postgres");
    if (string.IsNullOrWhiteSpace(postgresConnStr))
        postgresConnStr = builder.Environment.IsDevelopment()
            ? "Host=localhost;Database=netjournal;Username=netjournal;Password=netjournal"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");
    builder.Services.AddSingleton<IArticleRepository>(sp =>
        new PostgresArticleRepository(postgresConnStr));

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

    // Exception handler. AddProblemDetails registers IProblemDetailsService, which
    // CustomExeptionHandler's constructor depends on; without it the host fails to
    // build the DI container at startup (see the silent ExitCode=1 crash it caused).
    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<CustomExeptionHandler>();

    // Backs the dev-only Swagger middleware/UI below (app.UseSwagger/UseSwaggerUI).
    // Without AddSwaggerGen the ISwaggerProvider is unregistered and the middleware
    // throws 500 on every request, including the /api/* routes the frontend proxies.
    //
    // Minimal APIs never register IApiExplorer / IApiDescriptionProvider, which
    // Swashbuckle's SwaggerGenerator constructor requires; without it builder.Build()
    // throws "No constructor for type 'SwaggerGenerator' can be instantiated" and the
    // host dies at startup. AddControllers() registers them (MVC infra only — no
    // controllers or endpoints are added, so the minimal-API surface is unchanged).
    builder.Services.AddControllers();
    builder.Services.AddSwaggerGen();

    // /health/ready probes the two dependencies this API actually talks to. Search has no
    // RabbitMQ leg — it is query-only — so the broker is deliberately not in the list.
    builder.Services.AddHealthChecks()
        .AddCheck("postgres", new PostgresHealthCheck(postgresConnStr))
        .AddCheck("opensearch", new OpenSearchHealthCheck(osUrl));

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

    // Require a server-side API key in production. Development may run locally
    // without it, but still enforces it when one is explicitly configured.
    if (!string.IsNullOrWhiteSpace(apiKey))
    {
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/api"))
            {
                await next();
                return;
            }

            var suppliedKeys = context.Request.Headers["X-API-Key"];
            var suppliedKey = suppliedKeys.Count == 1 ? suppliedKeys[0] : null;
            var valid = suppliedKey is not null &&
                System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(suppliedKey),
                    System.Text.Encoding.UTF8.GetBytes(apiKey));
            if (!valid)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Unauthorized.");
                return;
            }
            await next();
        });
    }
    // /health/live answers "is this process up" and probes nothing, so it stays green while a
    // dependency is down — that is what /health/ready is for. Neither path starts with /api, so
    // the API-key middleware above does not gate them.
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
    app.MapHealthChecks("/health/ready");

    // Domain endpoint
    app.MapGet("/", () => "NetJournal Search API v1 - Running");

    // GET /api/articles - paginated list with query params
    app.MapGet("/api/articles", async (
        [AsParameters] GetArticlesRequest request,
        IDispatcher dispatcher,
        CancellationToken ct) =>
    {
        var query = new GetAllArticlesQuery(
            Query: request.Query, Companies: request.Companies, Persons: request.Persons,
            Countries: request.Countries, Cities: request.Cities,
            Events: request.Events, Tags: request.Tags,
            Year: request.Year, Month: request.Month, Day: request.Day,
            Page: request.Page, PageSize: request.PageSize);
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
            Query: request.Query, Companies: request.Companies, Persons: request.Persons,
            Countries: request.Countries, Cities: request.Cities,
            Events: request.Events, Tags: request.Tags,
            Year: request.Year, Month: request.Month, Day: request.Day,
            Page: request.Page, PageSize: request.PageSize);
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
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program { }
