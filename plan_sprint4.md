# Sprint 4 – Frontend Angular

## Goal
Provide a responsive search UI: article list, facet filters, pagination, and UX polish.

## 1. Angular Project
````bash
gn new netjournal-frontend --directory src/app --framework=angular --strict=true
cd src/app
ng add @angular/material@21
````

## 2. Core Components
- `article-list.component.ts` – paginated list.
- `search-filters.component.ts` – chips for companies, persons, tags, dates.
- `search-state.service.ts` – SignalR or RxJS Subject to hold query state.

## 3. API Service
````typescript
@Injectable({ providedIn: "root" })
export class ArticleService {
  constructor(private http: HttpClient) {}
  search(query: SearchQuery): Observable<SearchResponse> {
    return this.http.post<SearchResponse>("/api/articles/search", query);
  }
}
````

## 4. Design
- Material Design 3, ocean blue palette.
- Skeleton loaders for loading state.
- Infinite scroll or Material paginator.
- Facet chips show counts.

## 5. Testing
- Unit tests for components.
- Integration test using `ng test`.
- E2E tests with Cypress.

---

**Verification:**
- Build with `ng build --prod`.
- Run `ng serve` and confirm search results populate.
