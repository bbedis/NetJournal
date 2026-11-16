import { Component, OnInit, OnDestroy, inject, computed, effect, ChangeDetectionStrategy } from '@angular/core';
import { FormControl, FormsModule, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { MatToolbarModule } from '@angular/material/toolbar';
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

@Component({
  selector: 'app-search',
  imports: [
    MatToolbarModule,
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

    .search-toolbar {
      background: var(--color-primary);
      border-bottom: 1px solid var(--color-border);
      padding: var(--space-md) var(--space-lg);
    }

    .search-container {
      display: flex;
      gap: var(--space-xl);
      padding: var(--space-lg);
      max-width: 1600px;
      margin: 0 auto;
    }

    .filters-panel {
      width: 280px;
      flex-shrink: 0;
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: 12px;
      padding: var(--space-lg);
      position: sticky;
      top: 80px;
      max-height: calc(100vh - 100px);
      overflow-y: auto;
    }

    .results-panel {
      flex: 1;
      min-width: 0;
    }

    .search-input-wrapper {
      position: relative;
    }

    .search-input-wrapper .material-icons {
      position: absolute;
      left: 12px;
      top: 50%;
      transform: translateY(-50%);
      color: var(--color-muted);
      font-size: 22px;
    }

    .search-input-wrapper input {
      padding-left: 44px;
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
      border-radius: 999px;
      cursor: pointer;
      font-size: 0.75rem;
      transition: all 200ms ease;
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
        max-height: none;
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
  // Facet chips live in SearchStateService, which the text pipeline does not watch.
  // Re-run the search whenever any facet is active so results narrow live on chip click.
  private readonly facetEffect = effect(() => {
    const active =
      this.state.companies.length || this.state.persons.length ||
      this.state.countries.length || this.state.cities.length ||
      this.state.events.length || this.state.tags.length;
    if (active) this.runSearch();
  });

  // Date drilldown levels: unlike the keyword chips, a change to null (deselection)
  // MUST re-fire too, otherwise the date filter would stick. Track the (year, month,
  // day) key so exactly ONE search fires per state change — the cascade writes
  // (setYear → month+day reset) coalesce within a tick, so the key changes once.
  private lastDateKey: string | null = null;
  private readonly dateEffect = effect(() => {
    const key = `${this.state.year ?? ''}|${this.state.month ?? ''}|${this.state.day ?? ''}`;
    if (this.lastDateKey !== null && key !== this.lastDateKey) {
      this.runSearch();
    }
    this.lastDateKey = key;
  });

  ngOnInit(): void {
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

  viewArticle(article: Article): void {
    this.router.navigate(['/article', article.id]);
  }

  onArticleSelect(article: Article): void {
    this.viewArticle(article);
  }

  clearFilters(): void {
    this.state.reset();
    this.searchControl.setValue('');
  }
}
