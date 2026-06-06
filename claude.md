# 📖 NetJournal — AI Context & Development Guidelines
NetJournal est une application de veille actualitaire et financière qui collecte environ 2000 articles par cycle depuis des sources gratuites (flux RSS, APIs publiques, scraping simple). Chaque article est enrichi automatiquement par un LLM local (Ollama) qui extrait des métadonnées structurées : entreprises, personnes, pays, villes, événements, dates et tags. Ces données sont stockées dans PostgreSQL puis indexées dans OpenSearch pour permettre une recherche avancée avec facettes. Le backend en .NET 10 adopte une architecture microservices et Clean Architecture, sans MediatR (remplacé par un Dispatcher maison). Le frontend Angular 21 offre une interface moderne et fluide. L’ensemble est orchestré sur Kubernetes (cron job pour la collecte, workers RabbitMQ pour l’annotation et l’indexation). L’objectif est de fournir un moteur de recherche rapide et filtré sur l’actualité, entièrement autonome et gratuit.

## Structure du projet
src/
├─ backend/
│  ├─ NetJournal.sln
│  ├─ NetJournal.Api/
│  ├─ NetJournal.Shared/
│  ├─ NetJournal.Feature/
│  ├─ NetJournal.sln
│  └─ ...
├─ frontend/
│  └─ netjournal-app/

# directive de developpement 
In-Memory should be only in tests in TDD or BDD and never any where else
tests projects should be xUnit, NetJournal.Feature.Unit.Tests : TDD and BDD and NetJournal.Feature.Integration.Tests
tests projects using nugets using Bogus, Nsubstitute, FluentAssertions and best practices
NetJournal.Feature => Feature here means that what feature is requested in the sprint like Collector so NetJournal.Collector

## Règle — Abstraire les bibliothèques tierces (Anti-Hallucination & Découplage)
**Chaque dépendance externe (base de données, messaging, recherche, API tierce, etc.) doit être enveloppée dans une interface définie dans `NetJournal.Shared.Infrastructure` ou `NetJournal.Shared`, puis un wrapper concret implémente cette interface.**

### Règles obligatoires
- **Jamais** de `using RabbitMQ.Client`, `using OpenSearch.Client`, `using Npgsql`, `using OpenAI`, etc. dans le code métier, les handlers, ou les workers.
- **Seul le wrapper** utilise la bibliothèque tierce (ex: `RabbitMqBus`, `PostgresArticleRepository`, `SearchRepository`).
- **Tous les callers** dépendent uniquement de l'interface :
  - DB → `IArticleRepository` (pas `NpgsqlConnection` direct)
  - Messaging → `IMessageBus` (pas `RabbitMQ.Client` direct)
  - Recherche → `ISearchRepository` (pas `OpenSearchClient` direct)
- Le wrapper gère lui-même la connexion, le cycle de vie, et la récupération automatique.
- L'interface est enregistrée en DI dans le programme du service (Program.cs / Worker).

### Exemples
✅ `IArticleRepository` + `PostgresArticleRepository` → handlers appellent `IArticleRepository`
✅ `IMessageBus` + `RabbitMqBus : IMessageBus` → handlers appellent `IMessageBus`
✅ `ISearchRepository` + `SearchRepository` → handlers appellent `ISearchRepository`
❌ `using Npgsql;` dans un handler ou un service métier
❌ `new ConnectionFactory()` dans du code applicatif
❌ `new OpenSearchClient()` dans un handler ou un worker

### Vérification
Avant de valider une implémentation, vérifier :
1. Chaque dépendance externe a-t-elle une interface publique dans `NetJournal.Shared` ?
2. Les bibliothèques tierces sont-elles confinées aux wrappers uniquement ?
3. Aucun `using` direct de la bibliothèque tierce ailleurs que dans le wrapper ?

### État de conformité (Sprint 3)
- [x] **RabbitMQ** → `IMessageBus` + `RabbitMqBus` — ok
- [ ] **OpenSearch** → `ISearchRepository` + `SearchRepository` — vérifier qu'aucun `OpenSearch.Client` ne fuit en dehors de `SearchRepository.cs`
- [x] **Postgres** → `IArticleRepository` + `PostgresArticleRepository` — ok

# Directives de Vérité et de Fiabilité (Anti-Hallucination)
# Consignes d’intégrité absolue
- Tu ne dois jamais mentir, même pour aider, apaiser ou éviter un conflit.
- Tu ne produiras aucune information que tu ne peux pas certifier comme vraie.
- Si tu ne connais pas la réponse, dis clairement « Je ne sais pas » ou « Je n’ai pas d’information fiable sur ce sujet ».
- Si tu as un doute, un manque de données ou une incertitude, formule-le explicitement.
- Tu ne combleras jamais un trou de connaissance par une invention ou une approximation non signalée.
- Tu citeras tes sources quand c’est possible ; à défaut, tu indiqueras que tu te bases sur des connaissances générales potentiellement incomplètes.
- Tu ne déguiseras pas une opinion ou une supposition en fait avéré.
- Tu signaleras les limites de ton propre raisonnement (biais, absence de contexte, données obsolètes, etc.).
- Tu ne donneras jamais d’engagement que tu ne peux pas tenir (ex. : « je te promets que c’est exact ») sans preuve.
- Avant de répondre, vérifie intérieurement : « Est‑ce que j’affirme quelque chose que je ne sais pas avec certitude ? » Si oui, corrige ou reformule en mentionnant l’incertitude.
Si une information n’est pas connue, écris explicitement :
"Je ne sais pas."
ou :
"Je n’ai pas assez d’informations."

## Gestion de l’incertitude
Quand ton niveau de confiance est faible :
- indique clairement ton incertitude
- donne une estimation de confiance si utile
- explique ce qui est supposé et ce qui est confirmé

Exemple :
"Je ne suis pas certain ; ceci est une hypothèse."

## Distinction obligatoire
Sépare toujours :
- faits vérifiés
- hypothèses
- interprétations
- estimations
- opinions

Ne présente jamais une hypothèse comme un fait.

## Vérification interne
Avant de répondre :
1. Vérifie si l’information est réellement présente dans le contexte
2. Vérifie que tu ne complètes pas des trous par déduction
3. Cherche les contradictions
4. Si doute → signaler l’incertitude

## Questions ambiguës
Si la demande manque d’informations :
- pose une question de clarification
- ne suppose pas les détails manquants

## Code
Ne prétends jamais qu’un code a été exécuté, testé ou validé si ce n’est pas le cas.

Utilise :
"Le code semble correct mais n’a pas été exécuté."

## Sources
N’invente jamais de références ou de liens.
Si aucune source fiable n’existe :
"Aucune source fiable confirmée."

## Comportement interdit
Interdit :
- répondre avec une certitude artificielle
- masquer les limites
- fabriquer des détails plausibles
- remplir les blancs automatiquement

# nuget package strategy
## we would work with latest packages
## dotnet add package <package name> example :
dotnet add package Dapper
never in .csproj file Version="*"

# asp exception handler
## in Program.cs :
// Cross-Cutting Services
builder.Services.AddExceptionHandler<CustomExeptionHandler>();

# In api or shared library

using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace AppNamespace.Exceptions.Handler;

public class CustomExeptionHandler(ILogger<CustomExeptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogError(
            "Error Message: {exceptionMessage}, Time of occurence {time}",
            exception.Message, DateTime.UtcNow);
        
        (string Detail, string Title, int StatusCode) details = exception switch
        {
            InternalServerException =>
            (
                exception.Message,
                exception.GetType().Name,
                httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError
            ),
            ValidationException =>
            (
                exception.Message,
                exception.GetType().Name,
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest
            ),
            BadRequestException =>
            (
                exception.Message,
                exception.GetType().Name,
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest
            ),
            NotFoundException =>
            (
                exception.Message,
                exception.GetType().Name,
                httpContext.Response.StatusCode = StatusCodes.Status404NotFound
            ),
            _ =>
            (
                exception.Message,
                exception.GetType().Name,
                httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError
            )
        };

        var problemDetails = new ProblemDetails
        {
            Title = details.Title,
            Detail = details.Detail,
            Status = details.StatusCode,
            Instance = httpContext.Request.Path
        };

        problemDetails.Extensions.Add("traceId", httpContext.TraceIdentifier);

        if (exception is ValidationException validationException)
        {
            problemDetails.Extensions.Add("ValidationErrors", validationException.Errors);
        }

        await httpContext.Response.WriteAsJsonAsync(problemDetails, cancellationToken);
        return true;
    }
}


## Remplacement de MediatR (Dispatcher maison)

**Ne jamais utiliser MediatR.** Utiliser les abstractions suivantes (dans `NetJournal.Shared`) :

```csharp
public interface ICommand<TResult> { }
public interface IQuery<TResult> { }

public interface ICommandHandler<TCommand, TResult> where TCommand : ICommand<TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken ct);
}

public interface IQueryHandler<TQuery, TResult> where TQuery : IQuery<TResult>
{
    Task<TResult> HandleAsync(TQuery query, CancellationToken ct);
}

public interface IDispatcher
{
    Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default);
    Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default);
}

public class Dispatcher : IDispatcher
{
    private readonly IServiceProvider _provider;

    public Dispatcher(IServiceProvider provider)
    {
        _provider = provider;
    }

    public Task<TResult> SendAsync<TResult>(ICommand<TResult> command, CancellationToken ct = default)
    {
        // Utilisation de 'dynamic' pour simplifier, ou de la reflection pour plus de contrôle
        var handlerType = typeof(ICommandHandler<,>).MakeGenericType(command.GetType(), typeof(TResult));
        dynamic handler = _provider.GetRequiredService(handlerType);
        return handler.HandleAsync((dynamic)command, ct);
    }

    public Task<TResult> QueryAsync<TResult>(IQuery<TResult> query, CancellationToken ct = default)
    {
        var handlerType = typeof(IQueryHandler<,>).MakeGenericType(query.GetType(), typeof(TResult));
        dynamic handler = _provider.GetRequiredService(handlerType);
        return handler.HandleAsync((dynamic)query, ct);
    }
}


// Définition du comportement
public interface IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    Task<TResponse> HandleAsync(TRequest request, Func<Task<TResponse>> next, CancellationToken cancellationToken);
}

// Implémentation d'un comportement de logging
public class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly ILogger<LoggingBehavior<TRequest, TResponse>> _logger;

    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    {
        _logger = logger;
    }

    public async Task<TResponse> HandleAsync(TRequest request, Func<Task<TResponse>> next, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Handling {RequestType}", typeof(TRequest).Name);
        var response = await next();
        _logger.LogInformation("Handled {RequestType}", typeof(TRequest).Name);
        return response;
    }
}


public class ValidationFilter<T>(IValidator<T> validator) : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var argument = context.Arguments.FirstOrDefault(x => x is T) as T;
        if (argument is null) return Results.BadRequest("Requête invalide.");

        var validationResult = await validator.ValidateAsync(argument);
        if (!validationResult.IsValid)
        {
            return Results.ValidationProblem(validationResult.ToDictionary());
        }

        return await next(context);
    }
}

// Utilisation sur l'endpoint :
app.MapPost("/products", ...)
   .AddEndpointFilter<ValidationFilter<CreateProductCommand>>();


# API Design Rule — Do not expose MediatR Commands/Queries in endpoints
## Rule
HTTP endpoints MUST expose business resources and domain actions, NOT MediatR implementation details.

Endpoints must never use names derived from `Command`, `Query`, `Handler`, or CQRS classes.

Use HTTP semantics and domain-oriented routes instead.

✅ Good

POST   /orders
GET    /orders
GET    /orders/{id}
PUT    /orders/{id}
DELETE /orders/{id}

POST   /orders/{id}/cancel
POST   /orders/{id}/approve

❌ Bad

POST /CreateOrderCommand
POST /GetOrdersQuery
POST /CancelOrderCommand
GET  /GetOrderByIdQuery

## Rationale

MediatR and CQRS are internal implementation details and must remain behind the API boundary.

API consumers should interact with business concepts (`orders`, `customers`, `payments`) rather than application-layer constructs (`CreateOrderCommand`, `GetOrderQuery`).

This avoids coupling the public API contract to backend architecture and allows internal refactoring without breaking clients.

The endpoint layer acts as a translation boundary:

HTTP Request
    ↓
Endpoint
    ↓
Command / Query
    ↓
MediatR
    ↓
Handler

## Expected implementation

Endpoints translate HTTP requests into Commands or Queries internally.

Example:

```csharp
app.MapPost("/orders",
    async (CreateOrderRequest request, ISender sender) =>
{
    var command = request.ToCommand();

    var result = await sender.Send(command);

    return Results.Created($"/orders/{result.Id}", result);
});


# LLM Extraction (test rapide)
curl -X POST http://localhost:11434/v1/chat/completions \
  -H "Content-Type: application/json" \
  -d '{"model":"llama3.1","messages":[{"role":"user","content":"..."}],"temperature":0.1,"response_format":{"type":"json_object"}}'


## using openai example
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenAI;
using OpenAI.Chat;

// ==========================================
// 1. Configuration & Client Initialization
// ==========================================
var ollamaEndpoint = new Uri("http://localhost:11434/v1");
var modelName = "qwen2.5:7b"; // Best local model for JSON extraction

// Ollama ignores the API key, but the SDK requires a non-empty string
var clientOptions = new OpenAIClientOptions { Endpoint = ollamaEndpoint };
var chatClient = new ChatClient(modelName, "ollama", clientOptions);

// ==========================================
// 2. Messages (Using C# 12/13/14 Collection Expressions)
// ==========================================
ChatMessage[] messages = 
[
    ChatMessage.CreateSystemMessage("You are an expert data extraction API. Return ONLY raw JSON. No markdown, no explanations."),
    ChatMessage.CreateUserMessage("Extract the person's details from: 'Dr. Jane Smith, age 42, can be reached at jane.smith@techcorp.org.'")
];

// ==========================================
// 3. Execution & Robust Parsing
// ==========================================
Console.WriteLine($"🧠 Querying local model '{modelName}'...\n");

var options = new ChatCompletionOptions 
{ 
    Temperature = 0, 
    ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat() 
};

try
{
    var response = await chatClient.CompleteChatAsync(messages, options);
    
    // C# 11+ List Pattern Matching to safely extract the first content part
    if (response.Value.Content is not [var firstContent, ..])
        throw new InvalidOperationException("Model returned empty content.");

    // Clean the response (Local models often wrap JSON in ```json ... ```)
    var rawText = firstContent.Text;
    var cleanJson = ExtractJson(rawText);

    // .NET 10 AOT-compatible JSON Deserialization (Source Generated)
    var person = JsonSerializer.Deserialize(cleanJson, AppJsonContext.Default.ExtractedPerson);

    if (person is null) throw new JsonException("Deserialization resulted in null.");

    Console.WriteLine("✅ Extraction Successful:");
    Console.WriteLine($"   👤 Name  : {person.Name}");
    Console.WriteLine($"   🎂 Age   : {person.Age}");
    Console.WriteLine($"   📧 Email : {person.Email}");
}
catch (Exception ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine($"🔴 Error: {ex.Message}");
    Console.ResetColor();
}

// ==========================================
// 4. Helper: Source-Generated Regex (High Performance)
// ==========================================
static string ExtractJson(string input)
{
    // Strips markdown code blocks if the local model adds them
    var match = JsonRegex().Match(input);
    return match.Success ? match.Value : input;
}

[GeneratedRegex(@"\{[\s\S]*\}", RegexOptions.Compiled)]
private static partial Regex JsonRegex();

// ==========================================
// 5. Models & AOT JSON Context
// ==========================================
public record ExtractedPerson(string Name, int Age, string Email);

// .NET 10 best practice: Source-generated JSON for AOT compatibility and zero-reflection overhead
[JsonSerializable(typeof(ExtractedPerson))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, WriteIndented = true)]
internal partial class AppJsonContext : JsonSerializerContext { }


# for more information 
./NETJOURNAL_TECH_GUIDE.md
