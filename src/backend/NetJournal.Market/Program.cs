using FluentValidation;
using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared.Domain.Entities;
using NetJournal.Market.Infrastructure.Llm;
using NetJournal.Market.Infrastructure.Market;
using NetJournal.Market.Infrastructure.News;
using NetJournal.Market.Infrastructure.Repositories;
using NetJournal.Market.Validators;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.News;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
using NetJournal.Shared.Infrastructure.Repositories;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .ReadFrom.Configuration(new ConfigurationBuilder()
        .AddJsonFile("appsettings.json")
        .AddEnvironmentVariables()
        .Build())
    .CreateLogger();

try
{
    // Run-mode switch (decision #2): one image, four workloads.
    //   Market:RunMode=collect|articles|backfill → build host, run the pipeline ONCE, exit with code (K8s CronJob)
    //   Market:RunMode=api                        → WebApplication (K8s Deployment)
    var runMode = (Environment.GetEnvironmentVariable("MARKET__RUNMODE")
        ?? new ConfigurationBuilder().AddJsonFile("appsettings.json").AddEnvironmentVariables().Build()["Market:RunMode"]
        ?? "api").Trim().ToLowerInvariant();

    if (runMode is "collect" or "articles" or "backfill")
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSerilog();
        ConfigureServices(builder.Configuration, builder.Environment, builder.Services, consumeMarketChanges: false);
        builder.Services.AddCQRS(typeof(Program).Assembly);

        // One worker per pipeline: `collect` harvests quotes, `articles` writes drafts,
        // `backfill` loads history once.
        if (runMode == "articles")
            builder.Services.AddHostedService<NetJournal.Market.Worker.MarketArticlesWorker>();
        else if (runMode == "backfill")
            builder.Services.AddHostedService<NetJournal.Market.Worker.MarketBackfillWorker>();
        else
            builder.Services.AddHostedService<NetJournal.Market.Worker.MarketCollectWorker>();

        var host = builder.Build();
        await host.RunAsync();
    }
    else
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Host.UseSerilog();
        builder.Services.AddSerilog();

        // Never start a production API without its server-side authentication key
        // (decision #10: open in Development, X-API-Key outside).
        var apiKey = builder.Configuration["Authentication:ApiKey"];
        if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Authentication:ApiKey must be configured outside Development.");

        ConfigureServices(builder.Configuration, builder.Environment, builder.Services, consumeMarketChanges: true);
        builder.Services.AddCQRS(typeof(Program).Assembly);
        builder.Services.AddValidatorsFromAssembly(typeof(ProviderRequestValidator).Assembly);

        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<CustomExeptionHandler>();

        // The console's live channel. SignalR stays in Infrastructure; Program only maps it.
        builder.Services.AddSignalR();

        // Backs the dev-only Swagger middleware/UI below (same constraint as Search: minimal
        // APIs never register IApiExplorer, so AddControllers() is required for Swashbuckle).
        builder.Services.AddControllers();
        builder.Services.AddSwaggerGen();

        var app = builder.Build();

        app.UseExceptionHandler();

        app.MapHub<NetJournal.Market.Infrastructure.Messaging.MarketHub>("/hubs/market");

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwagger();
            app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "NetJournal Market API v1"));
        }

        // CORS (spec §5): Cors:AllowedOrigins — no Market: prefix, so the env var is
        // Cors__AllowedOrigins. Includes the admin app origin.
        var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (allowedOrigins.Length > 0)
        {
            app.UseCors(policy => policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod());
        }

        // Require a server-side API key outside Development (decision #10). Development runs
        // open locally; when a key is explicitly configured it is still enforced.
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

        app.MapGet("/", () => "NetJournal Market API v1 - Running");

        // ---------- providers CRUD ----------
        app.MapGet("/api/market/providers", async (IDispatcher dispatcher, CancellationToken ct) =>
        {
            var items = await dispatcher.QueryAsync(new GetProvidersQuery(), ct);
            return Results.Ok(items);
        });

        app.MapGet("/api/market/providers/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var provider = await dispatcher.QueryAsync(new GetProviderByIdQuery(id), ct);
            return provider is null ? Results.NotFound(new { message = "Provider non trouvé." }) : Results.Ok(provider);
        });

        app.MapPost("/api/market/providers", async (ProviderRequest request, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var provider = await dispatcher.SendAsync(new CreateProviderCommand(
                request.Name, request.BaseUrl, request.AuthHeader,
                request.RatePerMin, request.RatePerDay, request.RatePerMonth, request.Enabled), ct);
            return Results.Created($"/api/market/providers/{provider.Id}", provider);
        }).AddEndpointFilter<ValidationFilter<ProviderRequest>>();

        app.MapPut("/api/market/providers/{id:guid}", async (Guid id, ProviderRequest request, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var provider = await dispatcher.SendAsync(new UpdateProviderCommand(
                id, request.Name, request.BaseUrl, request.AuthHeader,
                request.RatePerMin, request.RatePerDay, request.RatePerMonth, request.Enabled), ct);
            return Results.Ok(provider);
        }).AddEndpointFilter<ValidationFilter<ProviderRequest>>();

        app.MapDelete("/api/market/providers/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            await dispatcher.SendAsync(new DeleteProviderCommand(id), ct);
            return Results.NoContent();
        });

        // ---------- instruments CRUD ----------
        app.MapGet("/api/market/instruments", async (IDispatcher dispatcher, CancellationToken ct) =>
        {
            var items = await dispatcher.QueryAsync(new GetInstrumentsQuery(), ct);
            return Results.Ok(items);
        });

        app.MapGet("/api/market/instruments/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var instrument = await dispatcher.QueryAsync(new GetInstrumentByIdQuery(id), ct);
            return instrument is null ? Results.NotFound(new { message = "Instrument non trouvé." }) : Results.Ok(instrument);
        });

        app.MapPost("/api/market/instruments", async (InstrumentRequest request, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var instrument = await dispatcher.SendAsync(new CreateInstrumentCommand(
                request.Symbol, request.Name, request.Kind, request.Continent, request.Country,
                request.Currency, request.ProviderId, request.FetchFrequency, request.Enabled), ct);
            return Results.Created($"/api/market/instruments/{instrument.Id}", instrument);
        }).AddEndpointFilter<ValidationFilter<InstrumentRequest>>();

        app.MapPut("/api/market/instruments/{id:guid}", async (Guid id, InstrumentRequest request, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var instrument = await dispatcher.SendAsync(new UpdateInstrumentCommand(
                id, request.Symbol, request.Name, request.Kind, request.Continent, request.Country,
                request.Currency, request.ProviderId, request.FetchFrequency, request.Enabled), ct);
            return Results.Ok(instrument);
        }).AddEndpointFilter<ValidationFilter<InstrumentRequest>>();

        app.MapDelete("/api/market/instruments/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            await dispatcher.SendAsync(new DeleteInstrumentCommand(id), ct);
            return Results.NoContent();
        });

        // POST /api/market/instruments/{id}/test — one live fetch to validate symbol/provider.
        app.MapPost("/api/market/instruments/{id:guid}/test", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var quote = await dispatcher.SendAsync(new TestInstrumentCommand(id), ct);
            return Results.Ok(quote);
        });

        // GET /api/market/instruments/{id}/quotes?from&to
        app.MapGet("/api/market/instruments/{id:guid}/quotes", async (
            Guid id, DateOnly? from, DateOnly? to, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var quotes = await dispatcher.QueryAsync(new GetQuotesQuery(id, from, to), ct);
            return Results.Ok(quotes);
        });

        // GET /api/market/runs
        app.MapGet("/api/market/runs", async (IDispatcher dispatcher, CancellationToken ct) =>
        {
            var runs = await dispatcher.QueryAsync(new GetRunsQuery(), ct);
            return Results.Ok(runs);
        });

        // POST /api/market/collect/trigger — manual run (same pipeline as CronJob).
        app.MapPost("/api/market/collect/trigger", async (IDispatcher dispatcher, CancellationToken ct) =>
        {
            var result = await dispatcher.SendAsync(new TriggerCollectCommand(), ct);
            return Results.Ok(result);
        });

        // ---------- articles (F2 review) ----------
        app.MapGet("/api/market/articles", async (IDispatcher dispatcher, CancellationToken ct) =>
        {
            var articles = await dispatcher.QueryAsync(new GetArticlesQuery(), ct);
            return Results.Ok(articles);
        });

        app.MapPut("/api/market/articles/{id:guid}", async (Guid id, ArticleUpdateRequest request, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var article = await dispatcher.SendAsync(new UpdateArticleCommand(id, request.Title, request.Body), ct);
            return Results.Ok(article);
        }).AddEndpointFilter<ValidationFilter<ArticleUpdateRequest>>();

        app.MapPost("/api/market/articles/{id:guid}/publish", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var article = await dispatcher.SendAsync(new PublishArticleCommand(id), ct);
            return article is null ? Results.NotFound(new { message = "Article non trouvé." }) : Results.Ok(article);
        });

        app.MapPost("/api/market/articles/{id:guid}/reject", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var article = await dispatcher.SendAsync(new RejectArticleCommand(id), ct);
            return article is null ? Results.NotFound(new { message = "Article non trouvé." }) : Results.Ok(article);
        });

        // Answers as soon as the rewrite is queued — one draft is one full LLM pass, and the
        // request must not hang for as long as the model takes. The row carries regenerating_at
        // until the pass finishes; the console polls the list and shows it there.
        app.MapPost("/api/market/articles/{id:guid}/regenerate", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
        {
            var article = await dispatcher.SendAsync(new RegenerateArticleCommand(id), ct);
            return article is null
                ? Results.NotFound(new { message = "Article non trouvé." })
                : Results.Accepted($"/api/market/articles/{id}", article);
        });

        app.Run();
    }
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

static void ConfigureServices(
    IConfiguration config, IHostEnvironment env, IServiceCollection services, bool consumeMarketChanges)
{
    var postgresConnStr = config.GetConnectionString("Postgres");
    if (string.IsNullOrWhiteSpace(postgresConnStr))
        postgresConnStr = env.IsDevelopment()
            ? "Host=localhost;Port=5432;Database=netjournal;Username=postgres;Password=postgres"
            : throw new InvalidOperationException("ConnectionStrings:Postgres is not configured");

    services.AddSingleton<IMarketProviderRepository>(_ => new PostgresMarketProviderRepository(postgresConnStr));
    services.AddSingleton<IMarketInstrumentRepository>(_ => new PostgresMarketInstrumentRepository(postgresConnStr));
    services.AddSingleton<IMarketInstrumentSourceRepository>(_ => new PostgresMarketInstrumentSourceRepository(postgresConnStr));
    services.AddSingleton<IMarketProviderUsageRepository>(_ => new PostgresMarketProviderUsageRepository(postgresConnStr));
    services.AddSingleton<IMarketQuoteRepository>(_ => new PostgresMarketQuoteRepository(postgresConnStr));
    services.AddSingleton<IMarketRunRepository>(_ => new PostgresMarketRunRepository(postgresConnStr));
    services.AddSingleton<IMarketArticleRepository>(_ => new PostgresMarketArticleRepository(postgresConnStr));

    services.AddSingleton<IMarketDataProviderFactory, MarketDataProviderFactory>();

    // Articles pipeline: news headlines come from the shared articles table through the
    // house abstraction (rule I1), and the LLM sits behind its own wrapper.
    services.AddSingleton<IArticleQuery>(_ => new PostgresArticleRepository(postgresConnStr));
    services.AddSingleton<IMarketArticleWriter, LlmArticleWriter>();

    // External news fallback for when the local corpus explains nothing. Behind INewsSource so
    // the handler never touches GDELT directly (rule I1).
    services.AddHttpClient<INewsSource, GdeltNewsSource>();

    // Runs a regeneration off the request. Scoped, not singleton: it publishes through
    // IPublishEndpoint, which MassTransit registers as scoped, and a singleton cannot consume
    // a scoped service. Everything else it holds is a singleton, so nothing is lost.
    services.AddScoped<IMarketArticleRegenerator, MarketArticleRegenerator>();

    AddRabbitMq(config, env, services, consumeMarketChanges);
}

/// <summary>
/// The broker leg: publishers in every run mode, the consumer only in `api` (it is the one
/// process holding the SignalR hub). Same key and same Development fallback as the Annotator
/// and Search — ConnectionStrings:RabbitMQ.
/// </summary>
static void AddRabbitMq(
    IConfiguration config, IHostEnvironment env, IServiceCollection services, bool consume)
{
    var rabbitConnStr = config.GetConnectionString("RabbitMQ");
    if (string.IsNullOrWhiteSpace(rabbitConnStr))
        rabbitConnStr = env.IsDevelopment()
            ? "amqp://guest:guest@localhost:5672/"
            : throw new InvalidOperationException("ConnectionStrings:RabbitMQ is not configured");

    services.AddMassTransit(x =>
    {
        if (consume)
            x.AddConsumer<NetJournal.Market.Infrastructure.Messaging.MarketChangedConsumer>();

        x.UsingRabbitMq((context, cfg) => cfg.Host(rabbitConnStr));
    });
}

public partial class Program { }