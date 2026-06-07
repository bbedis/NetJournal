# Sprint 4 – Frontend Angular & Backend Hardening

## Goal
Make the full stack end-to-end runnable: fix backend connectivity gaps, scaffold Angular 21 UI with Material 3, connect frontend to Search API, produce a production Docker setup.

## Current state vs. plan gaps

| Gap | Impact |
|---|---|
| SearchRepository DI uses in-memory config instead of IOptions | Fragile config, breaks env overrides |
| Search service not in docker-compose.dev.yml | Can't run alongside infra stack |
| No CORS middleware on Search API | Angular on :4200 can't reach Search on :5000 |
| No SwaggerUI on Search API | No API contract visibility for frontend dev |
| GET /api/articles accepts no filters | Can't filter articles without POST body |
| NetJournal.Search is an orphan stub | No real API layer exists |
| No Angular project exists | No UI |
| No Dockerfile for Angular | No production serving |

## Phase 0: Backend fixes (P0 — do first, frontend depends on these)

### 0.1 SearchRepository DI → IOptions pattern

**File to create:** `src/backend/NetJournal.Search/Application/SearchOptions.cs`
```csharp
public record SearchOptions
{
    public string? IndexName { get; set; }
}
```

**File to modify:** `src/backend/NetJournal.Search/Infrastructure/OpenSearch/SearchRepository.cs`
- Change constructor from `IConfiguration` to `IOptions<SearchOptions>`
- Use `options.Value.IndexName` instead of configuration lookups

**File to modify:** `src/backend/NetJournal.Search/Program.cs`
- Lines 29-39: Replace in-memory config factory with:
```csharp
var osIndexName = builder.Configuration["OpenSearch:IndexName"] ?? "netjournal-articles";
builder.Services.Configure<SearchOptions>(opt => opt.IndexName = osIndexName);
builder.Services.AddSingleton<ISearchRepository>(sp =>
    new SearchRepository(sp.GetRequiredService<IOptions<SearchOptions>>()));
```

### 0.2 CORS middleware on Search API

**File to modify:** `src/backend/NetJournal.Search/Program.cs`
- Add after `builder.Services.AddExceptionHandler<CustomExeptionHandler>();`:
```csharp
builder.Services.AddCors(opt =>
    opt.AddPolicy("dev", policy =>
        policy.WithOrigins("http://localhost:4200", "http://localhost:8080")
              .AllowAnyHeader()
              .AllowAnyMethod()));
```
- After `app.UseHttpsRedirection();` add:
```csharp
app.UseCors("dev");
app.UseSwaggerUI(); // for OpenAPI docs at /swagger
```

### 0.3 Add Search service to docker-compose.dev.yml

**File to modify:** `docker-compose.dev.yml`
- Add Search service:
```yaml
  search:
    build:
      context: ../backend/NetJournal.Search
      dockerfile: ../../docker/Search.Dockerfile
    ports:
      - "5000:8080"
    environment:
      - ASPNETCORE_ENVIRONMENT=Development
      - ConnectionStrings__Postgres=Host=postgres;Database=netjournal;Username=netjournal;Password=netjournal
      - ConnectionStrings__RabbitMQ=amqp://guest:guest@rabbitmq:5672/
      - ConnectionStrings__OpenSearch=http://opensearch:9200
      - OpenSearch__IndexName=netjournal-articles
    depends_on:
      - postgres
      - rabbitmq
      - opensearch
    networks:
      - netjournal
```

**File to create:** `docker/Search.Dockerfile`
```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY backend/NetJournal.Search/NetJournal.Search.csproj .
RUN dotnet restore
COPY backend/NetJournal.Search/ .
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "NetJournal.Search.dll"]
```

### 0.4 Add SwaggerUI to Search API

**File to modify:** `src/backend/NetJournal.Search/Program.cs`
- Already has `app.MapOpenApi()` in dev — add SwaggerUI middleware:
```csharp
app.UseSwagger();
app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "NetJournal Search API v1"));
```

### 0.5 Add GET /api/articles with query params

**File to modify:** `src/backend/NetJournal.Search/Program.cs`
- Replace existing inline `MapGet("/api/articles", ...)` with a parameter-bound version:
```csharp
app.MapGet("/api/articles", async (
    string? query,
    string[]? companies,
    string[]? persons,
    string[]? countries,
    string[]? cities,
    string[]? events,
    string[]? tags,
    string? fromDate,
    string? toDate,
    int page = 1,
    int pageSize = 20,
    IDispatcher dispatcher,
    CancellationToken ct) =>
{
    var result = await dispatcher.QueryAsync(new ArticleSearchQuery(
        Query: query,
        Companies: companies,
        Persons: persons,
        Countries: countries,
        Cities: cities,
        Events: events,
        Tags: tags,
        FromDate: fromDate,
        ToDate: toDate,
        Page: page,
        PageSize: pageSize), ct);
    return Results.Ok(new { items = result.Hits, total = result.Total, facets = result.Facets, page, pageSize });
});
```

### 0.6 SearchRepository nullability fix

**File to modify:** `src/backend/NetJournal.Search/Infrastructure/OpenSearch/SearchRepository.cs`
- Ensure constructor accepts non-nullable `IOptions<SearchOptions>`
- Verify no nullable reference warnings introduced

### 0.7 Build verification

```bash
dotnet build src/backend/NetJournal.sln
dotnet test src/backend/NetJournal.sln
```

## Phase 1: Angular 21 project scaffolding

### 1.1 Create Angular project

```bash
cd /Users/bacembadis/Projects/NetJournal/src/frontend
gn new netjournal-app --directory . --framework=angular --strict=true --style=scss --routing=false
cd netjournal-app
ng add @angular/material@21 --theme=indigo-pink
ng add @angular/cdk
```

### 1.2 Project structure

```
netjournal-app/
├── src/
│   ├── app/
│   │   ├── core/
│   │   │   ├── article.service.ts          — HTTP calls to Search API
│   │   │   ├── search-state.service.ts     — signal-based search state
│   │   │   └── interceptors/
│   │   │       └── error.interceptor.ts    — global error handling
│   │   ├── shared/
│   │   │   ├── models/
│   │   │   │   ├── article.model.ts        — Article, SearchResult, SearchFacets
│   │   │   │   └── search-query.model.ts   — ArticleSearchQuery
│   │   │   ├── components/
│   │   │   │   ├── search-filters/         — facet chip filters
│   │   │   │   ├── article-card/           — single article preview card
│   │   │   │   ├── skeleton-loader/        — loading placeholder
│   │   │   │   └── facet-count/            — facet with result count badge
│   │   │   └── pipes/
│   │   │       └── relative-date.pipe.ts    — "2 days ago" formatting
│   │   ├── features/
│   │   │   ├── search/
│   │   │   │   ├── search.component.ts     — main search page
│   │   │   │   ├── search.component.html   — list + sidebar layout
│   │   │   │   └── search.component.scss   — ocean blue layout
│   │   │   └── article/
│   │   │       ├── article-detail.component.ts
│   │   │       └── article-detail.component.html
│   │   ├── app.routes.ts
│   │   └── app.component.ts
│   ├── environments/
│   │   └── environment.ts                  — API_BASE_URL = 'http://localhost:5000'
│   └── index.html
├── Dockerfile
└── nginx.conf
```

### 1.3 Core models (TypeScript)

**`app/shared/models/article.model.ts`**
```typescript
export interface Article {
  id: string;
  title: string;
  content: string;
  url: string;
  sourceName: string;
  sourceType: string;
  publishedAt: string;
  collectedAt: string;
  status: string;
  metadata: Record<string, unknown>;
  companies?: string[];
  persons?: string[];
  countries?: string[];
  cities?: string[];
  events?: string[];
  tags?: string[];
}

export interface SearchResult {
  hits: Article[];
  total: number;
  facets: SearchFacets;
}

export interface SearchFacets {
  companies: string[];
  persons: string[];
  countries: string[];
  cities: string[];
  events: string[];
  tags: string[];
}
```

**`app/shared/models/search-query.model.ts`**
```typescript
export interface ArticleSearchQuery {
  query?: string;
  companies?: string[];
  persons?: string[];
  countries?: string[];
  cities?: string[];
  events?: string[];
  tags?: string[];
  fromDate?: string;
  toDate?: string;
  page: number;
  pageSize: number;
}
```

### 1.4 Core services

**`app/core/article.service.ts`**
```typescript
@Injectable({ providedIn: 'root' })
export class ArticleService {
  private readonly baseUrl = `${environment.apiBaseUrl}/api/articles`;

  constructor(private http: HttpClient) {}

  search(query: ArticleSearchQuery): Observable<SearchResult> {
    return this.http.post<SearchResult>(`${this.baseUrl}/search`, query);
  }

  getAll(params: ArticleSearchQuery): Observable<{items: Article[], total: number, facets: SearchFacets, page: number, pageSize: number}> {
    const searchParams = new HttpParams()
      .set('page', String(params.page))
      .set('pageSize', String(params.pageSize));

    if (params.query) searchParams.set('query', params.query);
    if (params.companies?.length) searchParams.set('companies', params.companies);
    if (params.persons?.length) searchParams.set('persons', params.persons);
    if (params.countries?.length) searchParams.set('countries', params.countries);
    if (params.cities?.length) searchParams.set('cities', params.cities);
    if (params.events?.length) searchParams.set('events', params.events);
    if (params.tags?.length) searchParams.set('tags', params.tags);
    if (params.fromDate) searchParams.set('fromDate', params.fromDate);
    if (params.toDate) searchParams.set('toDate', params.toDate);

    return this.http.get<any>(this.baseUrl, { params: searchParams });
  }

  getById(id: string): Observable<Article> {
    return this.http.get<Article>(`${this.baseUrl}/${id}`);
  }
}
```

**`app/core/search-state.service.ts`** — using Angular signals
```typescript
@Injectable({ providedIn: 'root' })
export class SearchStateService {
  private readonly _query = signal('');
  private readonly _companies = signal<string[]>([]);
  private readonly _persons = signal<string[]>([]);
  private readonly _countries = signal<string[]>([]);
  private readonly _cities = signal<string[]>([]);
  private readonly _events = signal<string[]>([]);
  private readonly _tags = signal<string[]>([]);
  private readonly _page = signal(1);
  private readonly _pageSize = signal(20);
  private readonly _results = signal<SearchResult | null>(null);
  private readonly _isLoading = signal(false);

  query = this._query.asReadonly();
  companies = this._companies.asReadonly();
  persons = this._persons.asReadonly();
  countries = this._countries.asReadonly();
  cities = this._cities.asReadonly();
  events = this._events.asReadonly();
  tags = this._tags.asReadonly();
  page = this._page.asReadonly();
  pageSize = this._pageSize.asReadonly();
  results = this._results.asReadonly();
  isLoading = this._isLoading.asReadonly();

  setQuery(q: string) { this._query.set(q); this._page.set(1); }
  setCompanies(c: string[]) { this._companies.set(c); this._page.set(1); }
  setPersons(c: string[]) { this._persons.set(c); this._page.set(1); }
  setCountries(c: string[]) { this._countries.set(c); this._page.set(1); }
  setCities(c: string[]) { this._cities.set(c); this._page.set(1); }
  setEvents(c: string[]) { this._events.set(c); this._page.set(1); }
  setTags(c: string[]) { this._tags.set(c); this._page.set(1); }
  setPage(p: number) { this._page.set(p); }

  currentFilter(): ArticleSearchQuery {
    return {
      query: this._query(),
      companies: this._companies(),
      persons: this._persons(),
      countries: this._countries(),
      cities: this._cities(),
      events: this._events(),
      tags: this._tags(),
      page: this._page(),
      pageSize: this._pageSize(),
    };
  }
}
```

### 1.5 Components

**`search.component.ts`** — main search page with sidebar + results
```typescript
@Component({
  selector: 'app-search',
  standalone: true,
  imports: [MatToolbar, MatInputModule, MatFormField, MatChipsModule, MatTableModule, MatPaginatorModule, MatCardModule],
  templateUrl: './search.component.html',
  styleUrl: './search.component.scss'
})
export class SearchComponent {
  readonly state = inject(SearchStateService);
  readonly articleService = inject(ArticleService);

  protected queryCtrl = new FormControl('', { nonNullable: true });
  protected pageSizeCtrl = new FormControl(20, { nonNullable: true });

  // Debounced search to avoid thrashing
  private searchSub? : Subscription;

  ngOnInit(): void {
    this.searchSub = combineLatest([
      this.state.query,
      this.state.companies,
      this.state.persons,
      this.state.page
    ]).pipe(
      debounceTime(300),
      switchMap(() => {
        this.state.setIsLoading(true);
        return this.articleService.search(this.state.currentFilter());
      })
    ).subscribe(result => {
      this.state.setResults(result);
      this.state.setIsLoading(false);
    });
  }

  ngOnDestroy(): void {
    this.searchSub?.unsubscribe();
  }

  onSearch(): void {
    this.state.setQuery(this.queryCtrl.value());
    this.state.setPage(1);
  }

  toggleFacet(type: keyof Pick<SearchStateService, 'companies'|'persons'|'countries'|'cities'|'events'|'tags'>, value: string): void {
    const current = this.state[type]() as string[];
    const updated = current.includes(value)
      ? current.filter(v => v !== value)
      : [...current, value];
    this.state[`set${type.charAt(0).toUpperCase()}${type.slice(1)}`](updated as [string]);
    this.state.setPage(1);
  }

  getFacets(): SearchFacets {
    return this.state.results()?.facets ?? { companies: [], persons: [], countries: [], cities: [], events: [], tags: [] };
  }
}
```

**`search.component.html`** — Material layout
```html
<mat-toolbar color="primary">
  <span>NetJournal</span>
  <mat-form-field appearance="outline" class="flex-grow">
    <mat-icon matPrefix>search</mat-icon>
    <input matInput placeholder="Search articles..." [formControl]="queryCtrl" (keyup.enter)="onSearch()">
  </mat-form-field>
</mat-toolbar>

<div class="content">
  <!-- Sidebar -->
  <aside class="sidebar">
    <mat-card *ngFor="let facet of ['companies', 'persons', 'countries', 'tags']">
      <mat-card-header><mat-card-title>{{ facet | titlecase }}</mat-card-title></mat-card-header>
      <mat-chip-set>
        <mat-chip *ngFor="let item of getFacets()[facet]"
                  (click)="toggleFacet(facet, item)">
          {{ item }}
          <mat-icon matChipRemove>close</mat-icon>
        </mat-chip>
      </mat-chip-set>
    </mat-card>
  </aside>

  <!-- Results -->
  <main class="results">
    <mat-spinner *ngIf="state.isLoading()" diameter="40"></mat-spinner>

    <mat-card *ngFor="let article of state.results()?.hits" class="article-card">
      <mat-card-header>
        <mat-card-title><a [routerLink]="['/article', article.id]">{{ article.title }}</a></mat-card-title>
        <mat-card-subtitle>{{ article.publishedAt | relativeDate }}</mat-card-subtitle>
      </mat-card-header>
      <mat-card-content>{{ article.content?.slice(0, 200) }}...</mat-card-content>
      <mat-card-actions>
        <mat-chip *ngFor="let tag of article.tags">{{ tag }}</mat-chip>
        <a mat-button [href]="article.url" target="_blank" color="primary">Read source</a>
      </mat-card-actions>
    </mat-card>

    <mat-paginator *ngIf="state.results()"
                   [length]="state.results()!.total"
                   [pageSize]="state.pageSize()"
                   [pageIndex]="state.page()"
                   (page)="state.setPage($event.pageIndex)">
    </mat-paginator>
  </main>
</div>
```

**`search.component.scss`** — ocean blue theme
```scss
.content {
  display: flex;
  min-height: calc(100vh - 64px);
}

.sidebar {
  width: 280px;
  padding: 16px;
  border-right: 1px solid #e0e0e0;
  overflow-y: auto;
  flex-shrink: 0;
}

.results {
  flex: 1;
  padding: 16px;
  overflow-y: auto;
}

.article-card {
  margin-bottom: 16px;
}
```

**`article-detail.component.ts`** — single article view
```typescript
@Component({
  selector: 'app-article-detail',
  standalone: true,
  imports: [MatCardModule, MatChipsModule, MatIconModule],
  templateUrl: './article-detail.component.html',
  styleUrl: './article-detail.component.scss'
})
export class ArticleDetailComponent {
  readonly articleId = inject(ActivatedRoute).snapshot.paramMap.get('id')!;
  readonly articleService = inject(ArticleService);
  article = this.articleService.getById(this.articleId);
}
```

### 1.6 Routing

**`app/app.routes.ts`**
```typescript
export const routes: Routes = [
  { path: '', redirectTo: 'search', pathMatch: 'full' },
  { path: 'search', component: SearchComponent },
  { path: 'article/:id', component: ArticleDetailComponent },
  { path: '**', redirectTo: 'search' },
];
```

### 1.7 Environment config

**`src/environments/environment.ts`**
```typescript
export const environment = {
  production: false,
  apiBaseUrl: 'http://localhost:5000'
};
```

**`src/environments/environment.prod.ts`**
```typescript
export const environment = {
  production: true,
  apiBaseUrl: '/api' // proxied by nginx in production
};
```

### 1.8 Error interceptor

**`app/core/interceptors/error.interceptor.ts`**
```typescript
export class ErrorInterceptor implements HttpInterceptor {
  intercept(req: HttpRequest<any>, next: HttpHandler): Observable<HttpEvent<any>> {
    return next.handle(req).pipe(
      catchError((httpError: HttpErrorResponse) => {
        const message = httpError.error?.title ?? httpError.error?.detail ?? 'An unexpected error occurred';
        console.error(`[HTTP ${httpError.status}] ${message}`);
        return throwError(() => new Error(message));
      })
    );
  }
}
```

**Register in `app/app.config.ts`**
```typescript
providers: [
  provideHttpClient(withInterceptors([ErrorInterceptor])),
  // ...
]
```

## Phase 2: Angular production build & serving

### 2.1 Angular Dockerfile

**`docker/frontend.Dockerfile`**
```dockerfile
# Build stage
FROM node:22-alpine AS build
WORKDIR /app
COPY frontend/netjournal-app/package*.json ./
RUN npm ci
COPY frontend/netjournal-app/ .
RUN npm run build -- --configuration production --output-path=./dist

# Production serving
FROM nginx:alpine
COPY frontend/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist/netjournal-app /usr/share/nginx/html
EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
```

### 2.2 nginx config

**`docker/nginx.conf`**
```nginx
server {
    listen 80;
    server_name localhost;
    root /usr/share/nginx/html;
    index index.html;

    # SPA fallback
    location / {
        try_files $uri $uri/ /index.html;
    }

    # Proxy API calls to Search service
    location /api/ {
        proxy_pass http://search:5000/api/;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
    }
}
```

### 2.3 Add frontend to docker-compose.dev.yml

```yaml
  frontend:
    build:
      context: ..
      dockerfile: docker/frontend.Dockerfile
    ports:
      - "8080:80"
    depends_on:
      - search
    networks:
      - netjournal
```

## Phase 3: Tests

### 3.1 Angular unit tests

| Test | What |
|---|---|
| `ArticleService.search()` calls POST `/api/articles/search` | HttpTestingController |
| `ArticleService.getById()` calls GET `/api/articles/{id}` | HttpTestingController |
| `SearchStateService.setQuery()` resets page to 1 | Signal assertions |
| `SearchComponent.onSearch()` triggers search | Component fixture.detectChanges |
| `ErrorInterceptor` extracts error message | HttpTestingController |

### 3.2 E2E tests with Cypress

| Test | What |
|---|---|
| Navigate to `/search` | Page loads, list shows |
| Type query in search box | Results update |
| Click facet chip | Filter applied, results filtered |
| Click article title | Navigate to detail page |
| Page navigation | Paginator works |

### 3.3 Backend unit tests (if needed)

- `SearchOptions` validation: ensure index name is not null
- `SearchRepository` integration test: already covered by `IndexerIntegrationTests`

## Phase 4: Cleanup

### 4.1 Remove orphan NetJournal.Search project

- Delete `src/backend/NetJournal.Search/` directory
- Remove from `NetJournal.sln`
- Or repurpose: if we plan a separate admin API later, rename to `NetJournal.Admin`

### 4.2 docker-compose.dev.yml final state

Services in order:
1. postgres (5432)
2. rabbitmq (5672)
3. opensearch (9200)
4. opensearch-dashboards (5601)
5. search (5000)
6. frontend (8080)

## Implementation order

1. **Backend fixes** (Phase 0) — 0.1 through 0.7
2. **Angular scaffolding** (Phase 1.1-1.2)
3. **Core models & services** (Phase 1.3-1.4)
4. **Components** (Phase 1.5)
5. **Routing & env** (Phase 1.6-1.8)
6. **Production Docker** (Phase 2)
7. **Tests** (Phase 3)
8. **Cleanup** (Phase 4)

## Verification checklist

- [ ] `dotnet build` — 0 errors, 0 warnings
- [ ] `dotnet test` — all tests pass
- [ ] `docker compose -f docker-compose.dev.yml up -d` — all 6 services start
- [ ] `http://localhost:8080` — Angular app loads
- [ ] Search page loads with articles from Search API
- [ ] Facet filters toggle and filter results
- [ ] Pagination works
- [ ] Article detail page shows full article
- [ ] `ng build --configuration production` — clean build

## Files to create/modify summary

### Backend (Search)
| File | Action |
|---|---|
| `NetJournal.Search/Application/SearchOptions.cs` | Create |
| `NetJournal.Search/Infrastructure/OpenSearch/SearchRepository.cs` | Modify constructor |
| `NetJournal.Search/Program.cs` | Modify DI, CORS, SwaggerUI, GET endpoint |

### Infrastructure
| File | Action |
|---|---|
| `docker-compose.dev.yml` | Modify (add search + frontend services) |
| `docker/Search.Dockerfile` | Create |
| `docker/frontend.Dockerfile` | Create |
| `docker/nginx.conf` | Create |

### Angular frontend
| File | Action |
|---|---|
| `src/frontend/netjournal-app/` | Create (full Angular project) |
| `src/frontend/netjournal-app/app/core/article.service.ts` | Create |
| `src/frontend/netjournal-app/app/core/search-state.service.ts` | Create |
| `src/frontend/netjournal-app/app/core/interceptors/error.interceptor.ts` | Create |
| `src/frontend/netjournal-app/app/shared/models/article.model.ts` | Create |
| `src/frontend/netjournal-app/app/shared/models/search-query.model.ts` | Create |
| `src/frontend/netjournal-app/app/features/search/search.component.ts/html/scss` | Create |
| `src/frontend/netjournal-app/app/features/article/article-detail.component.ts/html` | Create |
| `src/frontend/netjournal-app/app/app.routes.ts` | Create |
| `src/frontend/netjournal-app/app/app.config.ts` | Modify |
| `src/frontend/netjournal-app/src/environments/environment.ts` | Create/modify |
| Angular unit tests | Create in test files |
| Cypress E2E tests | Create in cypress/ |

### Cleanup
| File | Action |
|---|---|
| `src/backend/NetJournal.Search/` | Delete or repurpose |
| `NetJournal.sln` | Remove Api project entry |



Sprint 4 Progress Status

Completed

┌─────────────────────────────────────────────────────────────────┬───────────────────────────────────────────┐
│                              Task                               │                  Status                   │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ Backend fixes (SearchOptions DI, CORS, SwaggerUI, GET endpoint) │ Done — was already in place from Sprint 3 │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ Optional params order in Program.cs                             │ Fixed                                     │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ GetAllArticlesQuery optional params                             │ Fixed                                     │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ Angular project scaffolding                                     │ Done                                      │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ Angular build errors fixed (14+ issues)                         │ Fixed                                     │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ Frontend build                                                  │ Clean                                     │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ Backend build                                                   │ Clean (3 deprecation warnings)            │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ All tests                                                       │ 29/29 passed                              │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ .gitignore updated (node_modules/)                              │ Done                                      │
├─────────────────────────────────────────────────────────────────┼───────────────────────────────────────────┤
│ NetJournal.Api removed                                          │ Done                                      │
└─────────────────────────────────────────────────────────────────┴───────────────────────────────────────────┘

Remaining

┌──────────────────────────────────────────────────────────────────────────────────────────────────┬──────────┐
│                                               Item                                               │ Priority │
├──────────────────────────────────────────────────────────────────────────────────────────────────┼──────────┤
│ Angular Material explicitly in package.json (currently only @angular/cdk, not @angular/material) │ Medium   │
├──────────────────────────────────────────────────────────────────────────────────────────────────┼──────────┤
│ Angular unit tests (ArticleService, SearchStateService, ErrorInterceptor, SearchComponent)       │ Medium   │
├──────────────────────────────────────────────────────────────────────────────────────────────────┼──────────┤
│ Cypress E2E tests                                                                                │ Low      │
├────────────────────────────────────────────────────────────────────────────────┤
│ Production Docker setup (frontend.Dockerfile, nginx.conf)                                        │ Medium   │
├────────────────────────────────────────────────────────────────────────────────┤
│ ng build --configuration production verification                                                 │ Medium   │
└────────────────────────────────────────────────────────────────────────────────┘
