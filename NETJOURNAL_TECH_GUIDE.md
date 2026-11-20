# 🧠 NetJournal – Technical Architecture & Development Guide

> Ce fichier complète `claude.md` (qui contient les règles générales et les directives d'intégrité).
> Pour naviguer dans les plans de sprints et suivre l'avancement global, veuillez vous référer à [plan_summary.md](file:///Users/bacembadis/Projects/NetJournal/plan_summary.md).
> Respectez impérativement les règles de vérité, d'incertitude et de non-invention définies dans `claude.md`.

---

## 1. Contexte technique résumé

NetJournal est une application de veille actualitaire/finance qui collecte ~2000 articles depuis des sources gratuites (RSS, APIs, scraping).  
Chaque article est enrichi par un LLM externe (serveur compatible OpenAI, ex. Ollama / LM Studio / GPT, configuré via Llm:Endpoint) pour extraire des métadonnées structurées (entreprises, personnes, lieux, événements, dates, tags).  
Stockage PostgreSQL + indexation OpenSearch pour recherche avancée par facettes.  
Orchestration Kubernetes (CronJob pour collecteur, workers RabbitMQ).  
Backend .NET 10 / C# 14 – microservices, Clean Architecture, **sans MediatR** (Dispatcher maison).  
Frontend Angular 21 + Angular Material.

---

## 2. Architecture des microservices

| Service | Rôle |
|---------|------|
| `NetJournal.Collector` | Récupère les articles, stocke en PostgreSQL, publie dans RabbitMQ (`collector.ready`) |
| `NetJournal.Annotator` | Consomme `collector.ready` → appelle le LLM externe (Llm:Endpoint) → met à jour PostgreSQL (`metadata`, status=`annotated`) → publie `annotator.done`. Sur échec LLM après réessai : status=`failed` (non indexé), et le `RetryAnnotateWorker` re-publie `collector.ready` pour les `failed` / `pending_annotation` périmés. |
| `NetJournal.Indexer` | *N'a pas de projet dédié* — c'est le consumer `IndexerConsumer` (MassTransit `IConsumer<AnnotatorDoneMessage>`) **à l'intérieur de `NetJournal.Search`** : consomme `annotator.done` → indexe dans OpenSearch. |
| `NetJournal.Search` | API REST pour la recherche (OpenSearch) **et** héberge `IndexerConsumer` (indexation). Pas de service `Indexer` séparé. |
| `NetJournal.Shared` | Bibliothèque partagée (abstractions CQRS, Dispatcher, DTOs, exceptions) |

**Communication** : RabbitMQ – exchange `topic:netjournal.events`  
**Routing keys** : `collector.ready`, `annotator.done`

---

## 3. Remplacement de MediatR (Dispatcher maison)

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

L’implémentation du Dispatcher utilise la réflexion pour résoudre dynamiquement le handler approprié via IServiceProvider.
L’enregistrement des handlers se fait par scan d’assembly (Scrutor ou simple AddTransient).

4. Structure d’un microservice (Clean Architecture)


NetJournal.ServiceName/
├── Domain/
│   ├── Entities/
│   ├── Enums/
│   └── ValueObjects/
├── Application/
│   ├── Commands/
│   ├── Queries/
│   ├── Handlers/
│   └── Dispatcher/ (référence vers Shared)
├── Infrastructure/
│   ├── Data/ (Dapper repositories)
│   ├── Messaging/ (RabbitMQ publisher/consumer)
│   ├── Sources/ (RssReader, ApiReader, Scraper)
│   └── RateLimiting/ (Polly policies)
└── Worker/ ou Api/ (point d’entrée)



5. Base de données PostgreSQL

Table articles :

CREATE TABLE articles (
    id UUID PRIMARY KEY,
    title TEXT NOT NULL,
    content TEXT,
    url TEXT UNIQUE NOT NULL,
    source_name TEXT,
    published_at TIMESTAMP,
    collected_at TIMESTAMP DEFAULT NOW(),
    status TEXT DEFAULT 'pending_annotation', -- pending_annotation, annotated, indexed, failed
    metadata JSONB DEFAULT '{}',
    created_at TIMESTAMP DEFAULT NOW(),
    updated_at TIMESTAMP
);

CREATE INDEX idx_status ON articles(status);
CREATE INDEX idx_published ON articles(published_at DESC);
CREATE INDEX idx_metadata_gin ON articles USING GIN (metadata);


6. OpenSearch – mapping pour facettes
{
  "mappings": {
    "properties": {
      "companies": { "type": "keyword" },
      "persons": { "type": "keyword" },
      "countries": { "type": "keyword" },
      "cities": { "type": "keyword" },
      "events": { "type": "text" },
      "event_date": { "type": "date" },
      "article_date": { "type": "date" },
      "tags": { "type": "keyword" },
      "title": { "type": "text" },
      "content": { "type": "text" }
    }
  }
}

6b. Cas des métadonnées (bug corrigé 2026-11-09)
`AnnotateHandler` écrit la métadonnée en Postgres via `JsonSerializer.Serialize(metadata)`
(défaut `System.Text.Json` → clés **PascalCase** : `Companies`, `Persons`, `Countries`,
`Cities`, `Events`, `Tags`, `EventDate`). `IndexerConsumer` ré-lit l'article en BDD puis
`SearchRepository.IndexAsync` extraït les facettes. Avant la correction, `IndexAsync` cherchait
les clés en **minuscule** (`"companies"`, …) via `JsonElement.TryGetProperty`, qui est
**sensibles à la casse** : chaque lookup manquait → toutes les facettes indexées vides →
`fac_companies`/… = 0 buckets → la recherche et l'UI montraient des facettes vides malgré des
métadonnées riches en BDD.

Correction : la lecture côté index est désormais **tolérante à la casse** (`TryGetProp` :
essai exact puis balisage insensible à la casse), et le test de régression
`IndexerIntegrationTests.IndexAsync_ShouldPopulateFacets_FromPascalCaseDbMetadata` alimente
`IndexAsync` avec du JSON PascalCase (forme réelle de la BDD) et exige des facettes non vides —
il échoue sur l'ancien code minuscule, passe sur le code corrigé.

⚠️ La BDD reste la source de vérité en PascalCase. Le client OpenSearch serialise en
camelCase côté index, d'où l'apparente incohérence « Postgres PascalCase / OpenSearch minuscule » :
c'est le *reader* qui était cassé, pas l'écriture.

6c. Retry worker + statut `failed` (ajout 2026-11-09)

`LlmClient.ExtractAsync` réessaie la sortie vide/tronquée/transitoire du LLM
(`Llm:MaxAttempts` défaut 3, `Llm:RetryDelayMs` défaut 1500 ms). Après épuisement,
il lève `LlmExtractionException` au lieu de renvoyer des métadonnées vides — un payload
 parsé (même sans entités) est un résultat réel et ne relance pas l'appel.

`AnnotateHandler` traduit l'échec en status `failed` **sans** publier `annotator.done` :
un article `failed` n'est donc jamais indexé (pas de facettes creuses) tant qu'un réessai
ne réussit pas. La réussite marque `annotated` + publie `annotator.done` (inchangé).

`RetryAnnotateWorker` (`BackgroundService`, `NetJournal.Annotator/Worker/`) balaye
périodiquement les statuts `pending_annotation` et `failed` dont `updated_at` remonte
plus de `Retry:StaleMinutes` (défaut 15 min) — la fenêtre d'âge sert de back-off naturel
(un `failed` rafraîchit `updated_at` à chaque échec) — et re-publie `collector.ready`
pour chaque article périmé via le pipeline d'annotation existant (`AnnotateConsumer` →
`AnnotateHandler`) ; sérialisé par la limite de concurrence = 1 de l'endpoint annotator.

Config (env, optionnels) : `Retry:IntervalMinutes`=5, `Retry:StaleMinutes`=15, `Retry:BatchSize`=50.

⚠️ Découplage LLM-index désormais *conditionnel* : avant, LLM hors-ligne dégradait vers des
métadonnées vides mais indexées (l'article restait searchable). Maintenant, LLM hors-ligne =
`failed` + non indexé jusqu'au rétablissement. La porte e2e « Business » n'est pas affectée,
car le LLM est actif en e2e-full (extraction réussie → `annotated` indexé).

⚠️ Limite connue : pas de plafond d'essai / TTL — un article non-extractable tourne en boucle
toutes les `StaleMinutes`. Ajouter un `retry_count`/TTL si ça pose problème.

7. LLM externe (serveur compatible OpenAI)

Modèle par défaut : gpt-oss-20b (configurable, ex. gpt-4o-mini, llama3, qwen3)
Endpoint : Llm:Endpoint — URL OpenAI-compatible. Localement = LM Studio `http://localhost:1234/v1`
(dans un conteneur : `http://host.docker.internal:1234/v1`) ; Ollama `http://host:11434/v1` ;
GPT `https://api.openai.com/v1`. L'API key est ignorée par LM Studio/Ollama (placeholder `none`).
Configuré par environnement via LLM__ENDPOINT / LLM__MODEL / LLM__APIKEY dans netjournal-secrets.
En E2E-full (`docker-compose.e2e.full.yml`) le défaut pointe vers `http://host.docker.internal:1234/v1`
+ `gpt-oss-20b` (le LM Studio local de l'hôte) ; override via `LLM_ENDPOINT`/`LLM_MODEL`/`LLM_API_KEY`.

Le runner Playwright (`docker/e2e.full.Dockerfile`) exige que `@playwright/test` (`tests/e2e/package.json`,
pin exact) et l'image `mcr.microsoft.com/playwright:vX-noble` soient à la même version, sinon le run échoue
avec « Executable doesn't exist ». La version est un ARG unique (`PLAYWRIGHT_VERSION`) qui pilote l'étiquette
d'image, avec un garde-fou au build (échec si le package résolu diffère) et `scripts/verify-playwright-version.sh`
en pré-fight CI : un futur bump de `@playwright/test` sur npm ne peut donc plus casser la suite en silence.
Pour mettre à jour : incrémenter `PLAYWRIGHT_VERSION` ET `@playwright/test` (+ le lockfile) ensemble.
Prompt type (avec format JSON) :
{
  "model": "mistral",
  "prompt": "Extrait du texte suivant les entités au format JSON exact : { \"companies\": [], \"persons\": [], \"countries\": [], \"cities\": [], \"events\": [], \"event_date\": \"YYYY-MM-DD or null\", \"tags\": [] }. Texte : {content}",
  "format": "json",
  "stream": false
}



Appel via OpenAI SDK (exemple compatible Ollama)

Voir l’exemple fourni dans claude.md (section LLM Extraction).
Important : toujours nettoyer la réponse (retirer les balises markdown ```json) avant désérialisation.

8. Gestion des erreurs & exceptions (Program.cs)

Utiliser le CustomExeptionHandler fourni dans claude.md.
Ne pas utiliser de middleware personnalisé pour les exceptions – préférer IExceptionHandler.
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

9. API Design Rule (rappel de claude.md)

Les endpoints HTTP ne doivent jamais exposer Command, Query, Handler ou toute autre implémentation interne.
Utiliser des noms de ressources métier (ex: POST /articles/search).
La traduction requête HTTP → commande se fait dans l’endpoint, pas exposée à l’extérieur.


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

10. Conventions de code supplémentaires

Backend .NET

Async suffix : toutes les méthodes asynchrones doivent se terminer par Async.
Injection de dépendances : par constructeur, jamais de ServiceLocator.
Logs : utiliser ILogger<T> avec Serilog – niveau Info en production, Debug en dev.
Tests : xUnit + NSubstitute + Bogus + FluentAssertions + Testcontainers (Postgres, RabbitMQ). In‑memory est interdit sauf dans les tests TDD/BDD (règle issue de claude.md).
Gestion des rate limits : utiliser Polly (Retry, Circuit Breaker, RateLimiter) par source.






# LLM Extraction (test rapide)
# Default backend is a LOCAL LM Studio server (OpenAI-compatible) on :1234/v1, model gpt-oss-20b.
# The API key is ignored by LM Studio/Ollama but the SDK needs a non-empty value -> "none".
# Text mode: gpt-oss-20b REJECTS response_format "json_object", so the JSON shape is set by the
# system prompt and the first JSON object is pulled out of the free-form text afterwards.
curl -X POST http://localhost:1234/v1/chat/completions \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer none" \
  -d '{"model":"gpt-oss-20b","messages":[{"role":"user","content":"..."}],"temperature":0}'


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
// Default = local LM Studio (OpenAI-compatible). Override Llm:Endpoint / Llm:Model / Llm:ApiKey per env.
var endpoint = new Uri("http://localhost:1234/v1");
var modelName = "gpt-oss-20b";        // configurable: gpt-4o-mini, qwen3, ...
var apiKey = "none";                 // ignored by LM Studio/Ollama, required by the SDK

// The SDK requires a non-empty credential string even though LM Studio/Ollama ignore it.
var clientOptions = new OpenAIClientOptions { Endpoint = endpoint };
var chatClient = new OpenAIClient(apiKey, clientOptions).GetChatClient(modelName);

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
    // Text mode: gpt-oss-20b rejects response_format "json_object"; shape enforced by the prompt. 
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







Frontend Angular

Standalone components (Angular 17+)
État : Signal pour les filtres de recherche
Appels API : service dédié ArticleService avec typage fort
UI : Angular Material 21, skeleton loader, animations au hover












11. Déploiement Kubernetes (local VMs)






CronJob pour le collecteur (toutes les 6h)



apiVersion: batch/v1
kind: CronJob
metadata:
  name: collector-cron
  namespace: netjournal
spec:
  schedule: "0 */6 * * *"
  jobTemplate:
    spec:
      template:
        spec:
          containers:
          - name: collector
            image: netjournal/collector:latest
            envFrom:
            - configMapRef:
                name: netjournal-config
            - secretRef:
                name: netjournal-secrets
          restartPolicy: OnFailure

LLM (annotation) — serveur externe, aucune image déployée

Le LLM n'est plus un runtime d'inférence dans le cluster. L'annotateur appelle
n'importe quel serveur compatible OpenAI via `Llm:Endpoint` (Ollama `/v1`,
LM Studio, GPT, …). L'URL et le modèle sont un input par environnement, écrits
dans le Secret `netjournal-secrets` par `scripts/provision-k8s-secrets.sh` :

  LLM__ENDPOINT   http://host.docker.internal:1234/v1   (LM Studio, défaut E2E/dev local)
                  http://host:11434/v1                  (Ollama)
                  https://api.openai.com/v1             (GPT)
  LLM__MODEL      gpt-oss-20b (défaut) / gpt-4o-mini / qwen3
  LLM__APIKEY     clé requise pour GPT ; vide/« none » pour Ollama/LM Studio

Aucun StatefulSet/PVC Ollama n'est requis. L'image annotator reste légère et ne
contient aucun modèle. En E2E, `docker-compose.e2e.full.yml` ne déploie plus de
conteneur `ollama` : l'annotateur pointe `Llm:Endpoint` vers un serveur
OpenAI-compatible public (Ollama/LM Studio/GPT) fourni via `LLM_ENDPOINT`/
`LLM_MODEL`/`LLM_API_KEY`, et dégrade vers des métadonnées vides si l'endpoint
est absent.

`docker-compose.e2e.full.yml` simule la production bout-en-bout, **sans seed ni
mock**, en réutilisant les **mêmes images que le k8s prod** (`ghcr.io/bbedis/
netjournal-{collector,annotator,search,frontend}:latest`, cf. `k8s/20-23`) et les
versions d'infra de `k8s/10-12` (`postgres:17`, `rabbitmq:3.13-management`,
`opensearch:2.17.0`). La chaîne réelle tourne :
`Collector → RabbitMQ → Annotator (LLM réel) → Postgres → RabbitMQ → Search
(IndexerConsumer) → OpenSearch → API HTTP → Frontend`. `pull_policy: if_not_present`
utilise l'image poussée/cachée sinon reconstruit localement (même Dockerfile) ;
pour forcer l'image **déployée**, passer `pull_policy: always` (image à pousser sur ghcr).

Il y a **deux portes live-strict**, toutes deux en E2E :

1. *Porte full-flow* — attend que le pipeline produise, annote et indexe ≥1 article
   pour `E2E_GATE_QUERY` (défaut `"Business"`, alimenté par le feed Google News
   Business réel, source 0). Elle ne se contente pas de `total > 0` : elle exige
   **au moins un facet non vide** (companies/persons/countries/cities/events/tags),
   car un LLM qui tombe en panne dégrade vers des métadonnées vides — sans cette
   assertion, le test passerait sur des données creuses. Un LLM silencieux en panne
   fait donc échouer la suite.

2. *Porte per-feed DB* (`collector-real-feeds.spec.ts`) — interroge la table
   `articles` de Postgres (même DB que le collector) et exige **≥1 rangée par
   `source_name` réel** sur les 8 flux écon/finance (sources 1..8 : Le Monde, BFM,
   France Info x2, CNBC, Yahoo, FT, Investing.com). Live-strict : un feed mort/bloqué
   fait échouer la porte (pas de hollow-pass). Elle ne couvre PAS le 304/cooldown
   (non forçable sur les flux live) — c'est aux tests unitaires du collector
   (`ConditionalFetcherTests` / `RateLimiterFactoryTests` / `CollectArticlesHandlerTests`).

Le collector tourne sur **9 flux réels** (`Collector__Sources__Count=9` : 0 = Google
News Business, 1..8 = 8 flux écon/finance vérifiés), cap **par source**
`Collector__MaxArticlesPerCycle=3` sous un éventail parallèle borné
`Collector__MaxParallelSources=2` — le cycle reste fini à travers le LLM sérial.

Runner : `docker/e2e.full.Dockerfile` (lance `llm-smoke` + `full-flow` +
`collector-real-feeds`), one-shot `scripts/run-e2e-full.sh`. Un conteneur collector-only,
SANS LLM, existe aussi : `docker-compose.collector.real.yml`
(+ `scripts/run-e2e-collector.sh` / `verify-collector-real-feeds.sh`) qui prouve
*fetch → persist* par feed sans l'annotator ni OpenSearch. Prérequis : LM Studio (ou
serveur OpenAI compatible) avec `LLM_MODEL` chargé sur l'hôte + egress internet pour le
RSS. C'est la **seule** porte d'entrée E2E : un job `LlmPreflight` rapide (curl du
endpoint) précède `E2E-Full` dans le pipeline et bloque build/deploy si le LLM est down.
(L'ancien smoke au fixture, `docker-compose.e2e.yml` + `E2E_GATE_QUERY=Angular`, a été
supprimé.)

Configuration (ConfigMap)

apiVersion: v1
kind: ConfigMap
metadata:
  name: netjournal-config
  namespace: netjournal
data:
  POSTGRES_HOST: "postgres-service"
  RABBITMQ_HOST: "rabbitmq-service"
  OPENSEARCH_HOST: "opensearch-service"
  # LLM__ENDPOINT / LLM__MODEL / LLM__APIKEY ne sont PAS ici : serveur externe,
  # fournis via netjournal-secrets (voir scripts/provision-k8s-secrets.sh).
  COLLECTOR_SOURCES: "[{\"type\":\"rss\",\"url\":\"https://www.lemonde.fr/economie/rss_full.xml\",\"rateLimit\":10}, ...]"


12. Commandes utiles

dotnet build NetJournal.sln
dotnet test
dotnet run --project src/NetJournal.Search
dotnet format

Frontend

ng serve --open
ng build --configuration production
ng test

Infrastructure Docker Compose (développement local)
docker-compose -f docker-compose.dev.yml up -d

Kubernetes
kubectl apply -f k8s/00-namespace.yaml
kubectl apply -f k8s/01-configmap.yaml
scripts/provision-k8s-secrets.sh
kubectl apply -f k8s/

13. Rappel des règles d’intégrité (extraites de claude.md)

Ne jamais mentir, ne jamais inventer d’information.
Si vous ne savez pas, dites « Je ne sais pas ».
Distinguez toujours : faits vérifiés, hypothèses, interprétations, estimations.
Ne prétendez jamais qu’un code a été exécuté ou testé sans preuve.
Ne fabriquez pas de sources, de références ou de liens.
Ces règles sont impératives et priment sur toute autre considération technique.

14. Prochaines étapes pour Claude Code

Lire d’abord claude.md pour les règles générales et l’anti‑hallucination.
Utiliser ce fichier (NETJOURNAL_TECH_GUIDE.md) comme référence pour l’architecture, les patterns et les conventions.
En cas de conflit entre les deux, claude.md prévaut pour les règles d’intégrité ; le guide technique est subordonné.
