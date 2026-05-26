# Sprint 1.1 – Gap Fixes Implementation Plan

## Goal
Close all identified gaps from Sprint 0 and Sprint 1 before starting Sprint 2.

---

## Tasks

### A. Fix `ValidationException` → 400 in `CustomExceptionHandler`
**File:** `src/backend/NetJournal.Shared/Infrastructure/ExceptionHandling/CustomExeptionHandler.cs:24`
**Action:** Add `ValidationException => StatusCodes.Status400BadRequest` case in the switch. Single line.
**Tests:** Add assertion in `ExceptionTests.cs`.

---

### B. Verify `IExceptionHandler` middleware wiring in API
**File:** `src/backend/NetJournal.Api/Program.cs:19,25`
**Action:** ASP.NET Core 8+ auto-wires registered `IExceptionHandler` via `UseExceptionHandler()`. No code change needed. Mark as verified.

---

### C. Wire `RateLimiterFactory` into readers
**Files:** `RssReader.cs`, `ApiReader.cs`, `Scraper.cs`
**Action:** Inject `ResiliencePipeline` (from `RateLimiterFactory.Create(SourceConfig)`) into each reader. Wrap HTTP calls with `pipeline.ExecuteAsync(async ct => httpClient.GetStringAsync(url, ct))`.

---

### D. Shared `HttpClient` in ApiReader + Scraper
**Files:** `ApiReader.cs:26`, `Scraper.cs:25`
**Action:** Replace `new HttpClient()` with `static readonly HttpClient s_httpClient`, matching `RssReader` pattern. Add User-Agent in static constructor.

---

### E. Configurable scraper selectors
**Files:** `SourceConfig.cs`, `Scraper.cs`, `appsettings.json`
**Action:** Add `string? CssSelector` and `string? ArticleXpath` to `SourceConfig`. In `Scraper`, use them if provided, fallback to current hardcoded patterns. Update `appsettings.json` Sources.

---

### F. Batch insert performance
**File:** `PostgresArticleRepository.cs:12-55`
**Action:** Replace per-article loop with single batch SQL using temp table + `ON CONFLICT (url_hash) DO NOTHING`.

---

### G. Search endpoints in API
**File:** `src/backend/NetJournal.Api/Program.cs`
**Action:** Add placeholder endpoints:
- `GET /articles` -- paginated list stub
- `GET /articles/{id}` -- single article stub
- `GET /search` -- facets stub
Follow API Design Rule: domain routes, no Command/Query names.

---

## Dependency Order

```
A (ExceptionHandler)          -- independent
E (SourceConfig + Scraper)    -- changes SourceConfig VO
D (HttpClient static)         -- independent
C (RateLimiter wiring)        -- depends on E
G (API endpoints)             -- independent
F (Batch insert)              -- independent
```
