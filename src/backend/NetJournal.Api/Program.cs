using FluentValidation;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.ExceptionHandling;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.Debug()
    .WriteTo.File("logs/netjournal-api-.log", rollingInterval: RollingInterval.Day)
    .CreateLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Host.UseSerilog();

    builder.Services.AddOpenApi();
    builder.Services.AddExceptionHandler<CustomExeptionHandler>();
    builder.Services.AddValidatorsFromAssembly(typeof(Program).Assembly);
    builder.Services.AddSingleton<IDispatcher, Dispatcher>();

    var app = builder.Build();

    app.UseExceptionHandler();

    if (app.Environment.IsDevelopment())
        app.MapOpenApi();

    app.UseHttpsRedirection();

    // Domain endpoints
    app.MapGet("/", () => "NetJournal API v1 - Running");
    app.MapGet("/articles", (IConfiguration config, CancellationToken ct) =>
    {
        var page = int.Parse(config["Pages:DefaultPageSize"] ?? "20");
        return Results.Ok(new { items = Array.Empty<object>(), page, total = 0 });
    });
    app.MapGet("/articles/{id:guid}", () =>
        Results.NotFound(new { message = "Article non trouvé." }));
    app.MapGet("/search", () =>
        Results.Ok(new { facets = new { companies = Array.Empty<string>(), persons = Array.Empty<string>() }, hits = Array.Empty<object>() }));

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
