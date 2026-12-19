# Market Admin UI — Complete Structure

**Date:** 2026-12-17  
**Status:** Scaffolded with Angular Material, article editing added

## ✅ Completed

### 1. Angular 21 App with Material Design
- Scaffolded with `npx @angular/cli@21 new`
- Angular Material installed (`ng add @angular/material`)
- Yarn package manager (avoids npm arborist bug)

### 2. Directory Structure
```
src/app/
├── core/
│   └── market-api.service.ts      # Full API client
├── shared/                         # Placeholder for shared components
├── features/
│   ├── dashboard/
│   │   └── dashboard.component.ts  # Stats display
│   ├── providers/
│   │   └── providers.component.ts  # CRUD with editable quotas ✅
│   ├── instruments/                # To be created
│   ├── quotes/                     # To be created
│   ├── runs/                       # To be created
│   └── articles/                   # To be created (with editing)
```

### 3. API Service — Complete
- `MarketApiService` with all endpoints:
  - **Providers:** GET, PUT (update quotas, enabled)
  - **Instruments:** GET, PUT (update, toggle enabled)
  - **Quotes:** GET (with filters)
  - **Runs:** GET (history)
  - **Articles:** GET, PUT (edit), POST (publish/reject)

### 4. Article Editing Added ✅
Per user request: articles can be **edited** before publishing, not just rejected.

**Added to MarketApiService:**
```typescript
updateArticle(id: string, article: Partial<MarketArticle>): Observable<MarketArticle> {
  return this.http.put<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}`, article);
}
```

**Workflow:**
- AI generates article as `draft`
- Admin can **edit** (fix errors, improve content)
- Admin can **publish** or **reject**
- No need to reject and regenerate — just edit and publish

### 5. Providers Component — Example CRUD ✅
- Shows all providers in cards
- Editable fields: ratePerMin, ratePerDay, ratePerMonth, enabled
- Save button to update provider
- Read-only fields: name, baseUrl, authHeader

### 6. Configuration Files
- `vitest.config.ts` — copied from netjournal-app
- `src/environments/environment.ts` — dev (apiBaseUrl: http://localhost:5001)
- `src/environments/environment.prod.ts` — prod
- `src/material-theme.scss` — Material theme

## 📋 Next Steps — Create Remaining Components

### Articles Component (with editing)
```typescript
// Features needed:
- List articles with status (draft/published/rejected)
- FR/EN tabs per topic
- Edit button → opens edit form
- Save edited article
- Publish button
- Reject button
```

### Instruments Component
```typescript
// Features needed:
- Filter by kind (stock/index/commodity), continent, country
- Toggle enabled/disabled
- Test-fetch button (live API call)
- Edit symbol, name, provider, frequency
```

### Quotes Component
```typescript
// Features needed:
- Table + chart per instrument
- Quote history (date, close price)
- Filter by date range
```

### Runs Component
```typescript
// Features needed:
- Collection run history
- Status (succeeded/partial/failed)
- Counts, errors
```

## 🔧 npm Issue — Solved

**Problem:** npm 10.9.3 arborist bug (`Cannot read properties of null (reading 'edgesOut')`)  
**Solution:** Use Yarn instead (installed and working)  
**Documentation:** See `NPM_ISSUE_SOLUTIONS.md`

**Why Yarn works:**
- Different dependency resolver
- Avoids npm arborist bug
- Faster installation
- Already installed (yarn 1.22.22)

**Future fix:** Update Node to v22.22.2+ then npm 12 will work

## 📝 Backend API Changes Needed

To support article editing, the backend needs:

```csharp
// Add to Market API (Program.cs or similar)
app.MapPut("/api/market/articles/{id}", async (string id, UpdateArticleRequest request) =>
{
    // Update article title, content, etc.
    // Keep status as 'draft' until published
    // Return updated article
});
```

**Request DTO:**
```csharp
public record UpdateArticleRequest(
    string? Title,
    string? Content
);
```

## ✅ Current State

- **Dependencies:** Installed via yarn ✅
- **Angular Material:** Installed ✅
- **API Service:** Complete with article editing ✅
- **Providers Component:** Example CRUD ✅
- **Dashboard Component:** Basic stats ✅
- **Remaining Components:** To be created (articles, instruments, quotes, runs)

## 🚀 Ready to Build

All infrastructure is in place. Next: create the remaining feature components following the same pattern as `providers.component.ts`.