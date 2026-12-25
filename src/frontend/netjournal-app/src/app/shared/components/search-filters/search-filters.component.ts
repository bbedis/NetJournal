import { Component, effect, inject, signal, ChangeDetectionStrategy } from '@angular/core';
import { SearchStateService } from '@core/search-state.service';

export type FacetKey = 'companies' | 'persons' | 'countries' | 'cities' | 'events' | 'tags';

interface FacetGroup {
  key: FacetKey;
  label: string;
  icon: string;
}

const FACET_GROUPS: FacetGroup[] = [
  { key: 'companies', label: 'Companies', icon: 'business' },
  { key: 'persons', label: 'Persons', icon: 'person' },
  { key: 'countries', label: 'Countries', icon: 'public' },
  { key: 'cities', label: 'Cities', icon: 'location_city' },
  { key: 'events', label: 'Events', icon: 'event' },
  { key: 'tags', label: 'Tags', icon: 'local_offer' },
];

/** Chips shown per open group before the "+N more" disclosure. */
const CHIP_LIMIT = 12;

@Component({
  selector: 'app-search-filters',
  imports: [],
  templateUrl: './search-filters.component.html',
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [`
    .facet {
      border-bottom: 1px solid var(--color-divider);
    }

    .facet:last-of-type {
      border-bottom: none;
    }

    .facet-header {
      display: flex;
      align-items: center;
      gap: var(--space-sm);
      width: 100%;
      padding: 10px 0;
      background: none;
      border: none;
      font: inherit;
      font-size: 0.8125rem;
      font-weight: 500;
      color: var(--color-muted);
      cursor: pointer;
      transition: color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .facet-header:hover,
    .facet.open .facet-header {
      color: var(--color-foreground);
    }

    /* Icons take the colour of the label they sit beside, never their own. */
    .facet-header .material-icons {
      font-size: 18px;
      color: inherit;
    }

    .facet-label {
      flex: 1;
      text-align: left;
    }

    /* How many values are selected in a closed group — the only hint a collapsed
       section can give, so the rail never hides an active filter. */
    .facet-badge {
      min-width: 20px;
      padding: 0 6px;
      border-radius: 999px;
      background: var(--color-accent);
      color: var(--color-on-accent);
      font-size: 0.6875rem;
      font-weight: 700;
      line-height: 18px;
      text-align: center;
      border-radius: var(--shape-corner-full);
    }

    .facet-header .chevron {
      color: var(--color-muted);
      transition: transform var(--motion-duration-short) var(--motion-emphasized);
    }

    .facet.open .facet-header .chevron {
      transform: rotate(180deg);
    }

    .facet-body {
      padding: 0 0 var(--space-md);
      animation: nj-facet-open var(--motion-duration-short) var(--motion-standard-decelerate) both;
    }

    .filter-chips {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-xs);
    }

    .filter-chip {
      display: inline-flex;
      align-items: center;
      padding: 4px 10px;
      font: inherit;
      font-size: 0.75rem;
      color: var(--color-muted);
      background: var(--color-secondary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-full);
      cursor: pointer;
      transition: background-color var(--motion-duration-short) var(--motion-standard-decelerate),
        border-color var(--motion-duration-short) var(--motion-standard-decelerate),
        color var(--motion-duration-short) var(--motion-standard-decelerate);
      user-select: none;
    }

    .filter-chip:hover {
      border-color: var(--color-accent);
      color: var(--color-foreground);
    }

    .filter-chip.active {
      background: var(--color-accent);
      color: var(--color-on-accent);
      border-color: var(--color-accent);
    }

    .show-more {
      margin-top: var(--space-sm);
      padding: 2px 0;
      background: none;
      border: none;
      font: inherit;
      font-size: 0.75rem;
      color: var(--color-muted);
      cursor: pointer;
    }

    .show-more:hover {
      color: var(--color-foreground);
      text-decoration: underline;
    }

    @keyframes nj-facet-open {
      from {
        opacity: 0;
        transform: translateY(-4px);
      }
      to {
        opacity: 1;
        transform: none;
      }
    }
  `]
})
export class SearchFiltersComponent {
  private readonly state = inject<SearchStateService>(SearchStateService);

  readonly groups = FACET_GROUPS;

  // One group open at a time. That bound is what lets the rail live without a
  // scrollbar of its own — the page scrolls, not the panel.
  private readonly _open = signal<FacetKey | null>(null);
  private readonly _limit = signal(CHIP_LIMIT);

  constructor() {
    // Open the first populated group once facets arrive, so the rail is never blank.
    effect(() => {
      if (this._open() !== null || !this.state.results) return;
      const first = FACET_GROUPS.find((group) => this.getFacetValues(group.key).length > 0);
      if (first) this._open.set(first.key);
    });
  }

  getFacetValues(key: FacetKey): string[] {
    const results = this.state.results;
    if (!results) return [];

    switch (key) {
      case 'companies': return results.facets.companies;
      case 'persons': return results.facets.persons;
      case 'countries': return results.facets.countries;
      case 'cities': return results.facets.cities;
      case 'events': return results.facets.events;
      case 'tags': return results.facets.tags;
    }
  }

  getActiveValues(key: FacetKey): string[] {
    switch (key) {
      case 'companies': return this.state.companies;
      case 'persons': return this.state.persons;
      case 'countries': return this.state.countries;
      case 'cities': return this.state.cities;
      case 'events': return this.state.events;
      case 'tags': return this.state.tags;
    }
  }

  isActive(key: FacetKey, value: string): boolean {
    return this.getActiveValues(key).includes(value);
  }

  toggle(key: FacetKey, value: string): void {
    this.state.toggleFacet(key, value);
  }

  isOpen(key: FacetKey): boolean {
    return this._open() === key;
  }

  /** Selected-value count, shown on the collapsed header. */
  activeCount(key: FacetKey): number {
    return this.getActiveValues(key).length;
  }

  toggleGroup(key: FacetKey): void {
    if (this._open() === key) {
      this._open.set(null);
      return;
    }
    this._open.set(key);
    this._limit.set(CHIP_LIMIT);
  }

  visibleValues(key: FacetKey): string[] {
    return this.getFacetValues(key).slice(0, this._limit());
  }

  hiddenCount(key: FacetKey): number {
    return Math.max(0, this.getFacetValues(key).length - this._limit());
  }

  showMore(): void {
    this._limit.update((limit) => limit + CHIP_LIMIT);
  }
}