import { Component, OnInit, OnDestroy, inject, computed, effect, ChangeDetectionStrategy } from '@angular/core';
import { FormControl, FormsModule, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatChipsModule } from '@angular/material/chips';
import { MatCardModule } from '@angular/material/card';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { debounceTime, switchMap, Subscription } from 'rxjs';
import { ArticleService } from '../../core/article.service';
import { SearchStateService } from '../../core/search-state.service';
import { Article } from '../../shared/models/article.model';
import { ArticleCardComponent } from '../../shared/components/article-card/article-card.component';
import { SearchFiltersComponent } from '../../shared/components/search-filters/search-filters.component';
import { DateDrilldownComponent } from '../../shared/components/date-drilldown/date-drilldown.component';
import { HeaderComponent } from '../../shared/components/header/header.component';

@Component({
  selector: 'app-search',
  imports: [
    HeaderComponent,
    MatInputModule,
    MatFormFieldModule,
    MatIconModule,
    MatChipsModule,
    MatCardModule,
    MatProgressSpinnerModule,
    FormsModule,
    ReactiveFormsModule,
    ArticleCardComponent,
    SearchFiltersComponent,
    DateDrilldownComponent,
  ],
  providers: [],
  templateUrl: './search.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host {
      display: block;
      min-height: 100vh;
      background: var(--color-background);
    }

    .search-container {
      display: flex;
      gap: var(--space-xl);
      padding: var(--space-lg);
      max-width: 1600px;
      margin: 0 auto;
    }

    /* No max-height / overflow here on purpose: the facet rail is a bounded
       single-open accordion, so the panel fits and the page is the only scroller. */
    .filters-panel {
      width: 280px;
      flex-shrink: 0;
      align-self: flex-start;
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-large);
      padding: var(--space-lg);
      position: sticky;
      top: 80px;
    }

    .results-panel {
      flex: 1;
      min-width: 0;
    }

    /* A real search field: the wrapper owns the pill, the input fills it. The
       bare matInput had no width of its own, so it sat at its intrinsic ~187px
       and clipped the placeholder inside a 400px wrapper. */
    .search-input-wrapper {
      display: flex;
      align-items: center;
      gap: var(--space-sm);
      flex: 1;
      min-width: 0;
      max-width: 560px;
      background: var(--color-secondary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-full);
      padding: 6px var(--space-md);
      transition: border-color var(--motion-duration-short) var(--motion-standard-decelerate),
        box-shadow var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .search-input-wrapper:focus-within {
      border-color: var(--color-accent);
      box-shadow: 0 0 0 3px var(--color-focus-ring);
    }

    .search-input-wrapper > .material-icons {
      color: var(--color-muted);
      font-size: 20px;
      flex-shrink: 0;
    }

    .search-input-wrapper input {
      flex: 1;
      min-width: 0;
      background: none;
      border: none;
      outline: none;
      color: var(--color-foreground);
      font: inherit;
      font-size: 0.9375rem;
      padding: 4px 0;
    }

    .search-input-wrapper input::placeholder {
      color: var(--color-muted);
    }

    .search-clear {
      display: inline-flex;
      padding: 0;
      background: none;
      border: none;
      color: var(--color-muted);
      cursor: pointer;
      transition: color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .search-clear:hover {
      color: var(--color-foreground);
    }

    .results-header {
      display: flex;
      justify-content: space-between;
      align-items: center;
      margin-bottom: var(--space-lg);
    }

    .results-count {
      font-size: 0.875rem;
      color: var(--color-muted);
    }

    .page-size {
      display: flex;
      align-items: center;
      gap: var(--space-xs);
      font-size: 0.875rem;
      color: var(--color-muted);
    }

    .page-size select {
      background: var(--color-primary);
      color: var(--color-foreground);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-small);
      padding: 4px 8px;
      font: inherit;
      cursor: pointer;
    }

    .results-controls {
      display: flex;
      align-items: center;
      gap: var(--space-md);
      /* The count is conditional, so the controls must hold the right edge on
         their own or space-between would drop them to the left. */
      margin-left: auto;
    }

    .pager {
      display: flex;
      align-items: center;
      gap: var(--space-xs);
    }

    .pager-btn {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      padding: 2px;
      background: none;
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-small);
      color: var(--color-muted);
      cursor: pointer;
      transition: color var(--motion-duration-short) var(--motion-standard-decelerate),
        border-color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .pager-btn:hover:not(:disabled) {
      color: var(--color-foreground);
      border-color: var(--color-accent);
    }

    .pager-btn:disabled {
      opacity: 0.4;
      cursor: default;
    }

    /* Kept in the DOM for aria-live, but invisible: the pager shows only the
       two arrows, while a screen reader still hears which page it landed on. */
    .pager-label {
      position: absolute;
      width: 1px;
      height: 1px;
      margin: -1px;
      padding: 0;
      overflow: hidden;
      clip-path: inset(50%);
      white-space: nowrap;
      border: 0;
    }

    .active-filters {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-xs);
      margin-bottom: var(--space-md);
    }

    .clear-all-btn {
      display: inline-flex;
      align-items: center;
      gap: var(--space-xs);
      background: none;
      border: 1px solid var(--color-border);
      color: var(--color-muted);
      padding: 4px 12px;
      border-radius: var(--shape-corner-full);
      cursor: pointer;
      font-size: 0.75rem;
      transition: border-color var(--motion-duration-short) var(--motion-standard-decelerate),
        color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .clear-all-btn:hover {
      border-color: var(--color-destructive);
      color: var(--color-destructive);
    }

    .results-grid {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(360px, 1fr));
      gap: var(--space-md);
    }

    .loading-state {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      min-height: 300px;
      gap: var(--space-md);
      color: var(--color-muted);
    }

    .empty-state {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      min-height: 300px;
      gap: var(--space-md);
      color: var(--color-muted);
      text-align: center;
    }

    .empty-state .material-icons {
      font-size: 64px;
      opacity: 0.3;
    }

    @media (max-width: 1024px) {
      .search-container {
        flex-direction: column;
      }
      .filters-panel {
        width: 100%;
        position: static;
      }
      .results-grid {
        grid-template-columns: 1fr;
      }
    }

    @media (max-width: 768px) {
      .search-container {
        padding: var(--space-md);
      }
      .results-grid {
        grid-template-columns: 1fr;
      }
    }
  `]
})
export class SearchComponent implements OnInit, OnDestroy {
  private readonly articleService = inject(ArticleService);
  private readonly state = inject(SearchStateService);
  private readonly router = inject(Router);

  readonly searchControl = new FormControl('', { nonNullable: true });
  readonly isLoading = computed(() => this.state.isLoading);
  readonly query = computed(() => this.state.query);
  readonly results = computed(() => this.state.results?.hits ?? []);
  readonly total = computed(() => this.state.results?.total ?? 0);
  readonly pageSize = computed(() => this.state.pageSize);
  // 1-based, matching the API — not the 0-based index mat-paginator would use.
  readonly page = computed(() => this.state.page);
  readonly totalPages = computed(() =>
    Math.max(1, Math.ceil(this.total() / this.state.pageSize)),
  );
  readonly canPrevious = computed(() => this.state.page > 1);
  readonly canNext = computed(() => this.state.page < this.totalPages());
  // The result count and the pager only mean something once the user has narrowed
  // the corpus. On the default latest-articles view they are noise.
  readonly hasActiveFilters = computed(() =>
    this.state.companies.length > 0 || this.state.persons.length > 0 ||
    this.state.countries.length > 0 || this.state.cities.length > 0 ||
    this.state.events.length > 0 || this.state.tags.length > 0 ||
    this.state.year !== null || this.state.month !== null || this.state.day !== null,
  );

  get companies(): string[] { return this.state.companies; }
  get persons(): string[] { return this.state.persons; }
  get countries(): string[] { return this.state.countries; }
  get cities(): string[] { return this.state.cities; }
  get events(): string[] { return this.state.events; }
  get tags(): string[] { return this.state.tags; }
  get year(): number | null { return this.state.year; }
  get month(): number | null { return this.state.month; }
  get day(): number | null { return this.state.day; }

  private subscription: Subscription | null = null;
  // Facet chips live in SearchStateService, which the text pipeline does not watch. Re-run
  // the search whenever the facet selection changes. The old guard was `if (anyActive)`,
  // which skipped the re-run when the selection changed BACK to empty — so clicking the
  // last chip off unselected it in the UI but left the stale filtered results on screen.
  // Track the selection as a key (same shape as the date effect) so every change fires,
  // including the change back to nothing.
  private lastFacetKey: string | null = null;
  private readonly facetEffect = effect(() => {
    const key = this.facetKey();
    if (this.lastFacetKey !== null && key !== this.lastFacetKey) {
      // A new filter is a new result set — start it at page 1, like onPageSizeChange.
      this.state.setPage(1);
      this.runSearch();
    }
    this.lastFacetKey = key;
  });

  private facetKey(): string {
    return [
      this.state.companies, this.state.persons, this.state.countries,
      this.state.cities, this.state.events, this.state.tags,
    ].map((values) => values.join(',')).join('|');
  }

  // Date drilldown levels: unlike the keyword chips, a change to null (deselection)
  // MUST re-fire too, otherwise the date filter would stick. Track the (year, month,
  // day) key so exactly ONE search fires per state change — the cascade writes
  // (setYear → month+day reset) coalesce within a tick, so the key changes once.
  private lastDateKey: string | null = null;
  private readonly dateEffect = effect(() => {
    const key = `${this.state.year ?? ''}|${this.state.month ?? ''}|${this.state.day ?? ''}`;
    if (this.lastDateKey !== null && key !== this.lastDateKey) {
      this.state.setPage(1);
      this.runSearch();
    }
    this.lastDateKey = key;
  });

  // A completed news batch asks for the current query to be re-run in place (the banner's
  // "Go home" while already on /search). Same shape as the facet/date effects: the first run
  // is skipped — mounting the view is not a refresh request.
  private lastRefreshTick: number | null = null;
  private readonly refreshEffect = effect(() => {
    const tick = this.state.refreshTick;
    if (this.lastRefreshTick !== null && tick !== this.lastRefreshTick) {
      this.runSearch();
    }
    this.lastRefreshTick = tick;
  });

  ngOnInit(): void {
    // The state service is a root singleton: it outlives this component. Without this reset,
    // returning from an article re-ran the previous query while the input box was freshly
    // empty — results the user never asked for. Landing here is always a clean start.
    this.state.reset();
    this.lastDateKey = `${this.state.year ?? ''}|${this.state.month ?? ''}|${this.state.day ?? ''}`;
    this.lastFacetKey = this.facetKey();

    this.subscription = this.searchControl.valueChanges.pipe(
      debounceTime(300),
      switchMap((value) => {
        this.state.setQuery(value);
        this.state.setIsLoading(true);
        const q = this.state.toSearchQuery();
        return this.articleService.search(q);
      })
    ).subscribe({
      next: (result) => {
        this.state.setResults(result);
        this.state.setIsLoading(false);
      },
      error: () => {
        this.state.setIsLoading(false);
      }
    });
    // The home page is never empty: one empty-query search on load brings the latest
    // articles and their facets with it, before anyone types anything.
    this.runSearch();
  }

  private runSearch(): void {
    this.state.setIsLoading(true);
    const q = this.state.toSearchQuery();
    this.articleService.search(q).subscribe({
      next: (result) => {
        this.state.setResults(result);
        this.state.setIsLoading(false);
      },
      error: () => {
        this.state.setIsLoading(false);
      }
    });
  }

  ngOnDestroy(): void {
    this.subscription?.unsubscribe();
  }

  clearSearch(): void {
    this.searchControl.setValue('');
  }

  onPageSizeChange(event: Event): void {
    const value = Number((event.target as HTMLSelectElement).value);
    if (!value || value === this.state.pageSize) return;
    this.state.setPageSize(value);
    this.state.setPage(1);
    this.runSearch();
  }

  /** Clamped, so a stale page number from a shrunken result set cannot request an empty page. */
  goToPage(page: number): void {
    const target = Math.min(Math.max(1, page), this.totalPages());
    if (target === this.state.page) return;
    this.state.setPage(target);
    this.runSearch();
  }

  viewArticle(article: Article): void {
    this.router.navigate(['/article', article.id]);
  }

  onArticleSelect(article: Article): void {
    this.viewArticle(article);
  }

  clearFilters(): void {
    this.state.reset();
    // Pre-seed the date and facet trackers with the post-reset keys so those effects stay
    // quiet; runSearch below owns the single re-request of the empty query.
    this.lastDateKey = `${this.state.year ?? ''}|${this.state.month ?? ''}|${this.state.day ?? ''}`;
    this.lastFacetKey = this.facetKey();
    this.searchControl.setValue('', { emitEvent: false });
    this.runSearch();
  }
}
