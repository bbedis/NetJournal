using FluentValidation;
using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Core;
using NetJournal.Market.Domain.Entities;
using NetJournal.Market.Infrastructure.Messaging;
using NetJournal.Market.Validators;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
using NetJournal.Shared.Infrastructure.Health;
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
    // API only (decision #2): the worker workloads (collect|articles|backfill) live in
    // NetJournal.Market.Worker. This process is the WebApplication; it reuses the shared
    // registrations from NetJournal.Market.Core and adds the SignalR consumer, because it is
    // the one process holding the hub.
    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();
    builder.Services.AddSerilog();

    // Never start a production API without its server-side authentication key
    // (decision #10: open in Development, X-API-Key outside).
    var apiKey = builder.Configuration["Authentication:ApiKey"];
    if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(apiKey))
        throw new InvalidOperationException("Authentication:ApiKey must be configured outside Development.");

    // The consumer is registered here, not in Core: it holds IHubContext<MarketHub> and so
    // belongs to the web project. It rides along in the one AddMassTransit call Core makes —
    // MassTransit refuses a second one per container.
    // The endpoint has to be declared here too: AddConsumer only registers the type, so without a
    // ReceiveEndpoint nothing is ever bound to the message and Consume never runs — the hub stays
    // silent while every console sits on a connected socket.
    builder.Services.AddMarketCore(builder.Configuration, builder.Environment,
        x => x.AddConsumer<MarketChangedConsumer>(),
        (cfg, context) => cfg.ReceiveEndpoint("market-changed", e =>
            e.ConfigureConsumer<MarketChangedConsumer>(context)));

    builder.Services.AddValidatorsFromAssembly(typeof(ProviderRequestValidator).Assembly);

    builder.Services.AddProblemDetails();
    builder.Services.AddExceptionHandler<CustomExeptionHandler>();

    // The console's live channel. SignalR stays in Infrastructure; Program only maps it.
    builder.Services.AddSignalR();

    // Backs the dev-only Swagger middleware/UI below (same constraint as Search: minimal
    // APIs never register IApiExplorer, so AddControllers() is required for Swashbuckle).
    builder.Services.AddControllers();
    builder.Services.AddSwaggerGen();

    // /health/ready probes Postgres, the one dependency this API cannot serve without.
    //
    // OpenSearch is deliberately absent: its only leg here is telemetry, which AddTelemetry is
    // designed to degrade when the cluster is down, so gating readiness on it would report a
    // healthy API as unready. RabbitMQ is absent too — MassTransit exposes no connectivity
    // surface I could verify, and an unverified probe is worse than a named gap.
    builder.Services.AddNetJournalHealthChecks(
        builder.Configuration.GetConnectionString("Postgres")
        ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured"));

    // OTLP: this process emits; the collector decides where telemetry lands.
    builder.AddNetJournalTelemetry();

    var app = builder.Build();

    app.UseExceptionHandler();

    app.MapHub<MarketHub>("/hubs/market");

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

    // /health/live and /health/ready. Neither starts with /api, so the API-key middleware above
    // does not gate them — a probe that needs a key is not a probe.
    app.MapNetJournalObservability();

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

    // Published-only reads for the public app. Deliberately not a ?status= parameter: a public
    // endpoint must not be one query string away from serving draft or rejected text.
    app.MapGet("/api/market/articles/published", async (string? language, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var articles = await dispatcher.QueryAsync(new GetPublishedArticlesQuery(language), ct);
        return Results.Ok(articles);
    });

    // The home page rail: one note per subject, newest session first, each carrying the subject's
    // move ON ITS OWN SESSION DATE and only those clearing the threshold. Not a ?status= style
    // leak — the published filter and the selection are both the store's, see GetSubjectsAsync.
    //
    // `language` is required and checked here rather than left to the binder: a non-nullable
    // string parameter is only an annotation at runtime, and the framework's own "not provided"
    // answer for it is a 500 — a client mistake reported as a server fault.
    app.MapGet("/api/market/articles/subjects", async (
        string? language, decimal? minMovePct, int? count,
        IDispatcher dispatcher, CancellationToken ct) =>
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Results.BadRequest(new
            {
                message = "language is required: the rail carries one note per subject, so both languages at once is not a list.",
            });
        }

        var subjects = await dispatcher.QueryAsync(
            new GetArticleSubjectsQuery(language, minMovePct ?? 2m, Math.Clamp(count ?? 5, 1, 50)), ct);
        return Results.Ok(subjects);
    });

    app.MapGet("/api/market/articles/{id:guid}", async (Guid id, IDispatcher dispatcher, CancellationToken ct) =>
    {
        var article = await dispatcher.QueryAsync(new GetPublishedArticleQuery(id), ct);
        return article is null
            ? Results.NotFound(new { message = "Article non trouvé." })
            : Results.Ok(article);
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