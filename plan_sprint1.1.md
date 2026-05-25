# Sprint 1.1 – Gap Fixes

## Goal
Close the identified gaps in Sprint 0 and Sprint 1 implementations.

---

## Sprint 0 Gaps

### 1. Fix `ValidationException` handling in `CustomExceptionHandler`

**File:** `src/backend/NetJournal.Shared/Infrastructure/ExceptionHandling/CustomExeptionHandler.cs`
**Line:** 23-29

**Problem:** `ValidationException` is not mapped in the switch. Falls through to `_` → HTTP 500. Should return 400.

**Fix:** Add explicit case:
```csharp
ValidationException => StatusCodes.Status400BadRequest,
```

---

### 2. Add search endpoints to API

**File:** `src/backend/NetJournal.Api/Program.cs`

**Problem:** `Program.cs` has only a stub `GET /` endpoint. No search, no article endpoints.

**Fix:** Add minimal search endpoint (Sprint 3 will provide OpenSearch, but placeholder needed):
- `GET /articles` — paginated article list
- `GET /articles/{id}` — single article by ID
- `GET /search` — advanced search with facets

---

### 3. Add `appsettings.json` to Collector

**File:** `src/backend/NetJournal.Collector/appsettings.json` (missing)

**Problem:** `Program.cs` references `appsettings.json` for connection strings and source config, but the file doesn't exist. Runtime falls back to hardcoded defaults.

**Fix:** Create `appsettings.json` with:
- `ConnectionStrings:Postgres`
- `ConnectionStrings:RabbitMQ`
- `Collector:Sources` array
- `Collector:PollingIntervalHours`
- `Collector:MaxArticlesPerCycle`

---

### 4. API `IExceptionHandler` registration order

**File:** `src/backend/NetJournal.Api/Program.cs`

**Problem:** `AddExceptionHandler<CustomExeptionHandler>()` is called but `UseExceptionHandler()` comes after. Per ASP.NET Core docs, `UseExceptionHandler()` middleware must reference the handler — or the service registration alone doesn't auto-wire the middleware.

**Fix:** Ensure `app.UseExceptionHandler()` picks up the registered handler (verify behavior, or explicitly pass the handler type).

---

## Sprint 1 Gaps

### 5. Wire `RateLimiterFactory` into readers

**File:** `src/backend/NetJournal.Collector/Infrastructure/RateLimiting/RateLimiterFactory.cs`
**Consumed by:** `RssReader`, `ApiReader`, `Scraper`

**Problem:** `RateLimiterFactory` is fully written but never called. Readers have no rate limiting or retry logic.

**Fix:** Inject `ResiliencePipeline` from factory into each reader, wrap `GetStringAsync` calls:
```csharp
var response = await pipeline.ExecuteAsync(async ct =>
    await httpClient.GetStringAsync(url, ct));
```

---

### 6. Shared `HttpClient` in readers

**File:** `src/backend/NetJournal.Collector/Infrastructure/Sources/ApiReader.cs`
**File:** `src/backend/NetJournal.Collector/Infrastructure/Sources/Scraper.cs`

**Problem:** `ApiReader` and `Scraper` instantiate `new HttpClient()` per call → socket exhaustion under load. `RssReader` uses a static client (correct pattern).

**Fix:** Use `IHttpClientFactory` or `static readonly HttpClient` per reader class.

---

### 7. Configurable scraper XPath

**File:** `src/backend/NetJournal.Collector/Infrastructure/Sources/Scraper.cs`
**Line:** 35-37

**Problem:** XPath selectors are hardcoded (`/a/`, `/article/`, `/2026`, `/2025`). Breaks for any source with different URL patterns.

**Fix:** Add `LinkPattern` or `ArticleSelectors` property to `SourceConfig` (e.g., `CSS: a.article-link`, `XPATH: //div[@class='article']/a`).

---

### 8. Batch insert performance

**File:** `src/backend/NetJournal.Collector/Infrastructure/Repositories/PostgresArticleRepository.cs`
**Line:** 29-52

**Problem:** `InsertUniqueAsync` loops per article with individual `INSERT ... ON CONFLICT DO NOTHING` statements. At 2000 articles, that's 2000 roundtrips.

**Fix:** Use batch insert via `INSERT ... SELECT unnest(...)` or Dapper's `BulkInsert`-style approach with a temp table for 2000+ articles.

---

### 9. `ValidationException` handler gap (repeated from Sprint 0)

See gap #1 above — `CustomExceptionHandler` is shared between API and any future service using ASP.NET Core.

---

## Verification

| # | Check | Command |
|---|---|---|
| 1 | `ValidationException` returns 400 | `curl -v -X POST /articles -H "Content-Type: application/json" -d '{"bad": "data"}'` |
| 2 | Collector starts with config | `dotnet run --project src/backend/NetJournal.Collector` (with docker-compose dev up) |
| 3 | Rate limiter active | Check Polly metrics or log for throttled requests |
| 4 | No socket exhaustion under load | Run Collector with 50+ sources, monitor connections |
| 5 | Batch insert timing | Measure `InsertUniqueAsync` for 2000 articles |
| 6 | Scraper configurable | Verify `SourceConfig.LinkPattern` used in `Scraper` |
| 7 | All tests pass | `dotnet test` |
