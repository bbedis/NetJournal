import { Component, inject, signal } from '@angular/core';
import { NgFor } from '@angular/common';
import { SearchStateService } from '@core/search-state.service';

interface FacetGroup {
  key: 'companies' | 'persons' | 'countries' | 'cities' | 'events' | 'tags';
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

@Component({
  selector: 'app-search-filters',
  imports: [NgFor],
  templateUrl: './search-filters.component.html',
  styles: [`
    .filter-section {
      margin-bottom: var(--space-lg);
    }

    .filter-header {
      display: flex;
      align-items: center;
      gap: var(--space-sm);
      font-size: 0.875rem;
      font-weight: 600;
      color: var(--color-foreground);
      margin-bottom: var(--space-sm);
      text-transform: uppercase;
      letter-spacing: 0.05em;
    }

    .filter-header .material-icons {
      font-size: 18px;
      color: var(--color-accent);
    }

    .filter-chips {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-xs);
    }

    .filter-chip {
      display: inline-flex;
      align-items: center;
      gap: 4px;
      padding: 4px 10px;
      font-size: 0.75rem;
      color: var(--color-muted);
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: 999px;
      cursor: pointer;
      transition: all 200ms ease;
      user-select: none;
    }

    .filter-chip:hover {
      border-color: var(--color-accent);
      color: var(--color-foreground);
    }

    .filter-chip.active {
      background: var(--color-accent);
      color: var(--color-on-primary);
      border-color: var(--color-accent);
    }

    .filter-chip .count {
      font-size: 0.625rem;
      opacity: 0.7;
    }
  `]
})
export class SearchFiltersComponent {
  private readonly state = inject<SearchStateService>(SearchStateService);

  readonly groups = FACET_GROUPS;

  getFacetValues(key: FacetGroup['key']): string[] {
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

  getActiveValues(key: FacetGroup['key']): string[] {
    switch (key) {
      case 'companies': return this.state.companies;
      case 'persons': return this.state.persons;
      case 'countries': return this.state.countries;
      case 'cities': return this.state.cities;
      case 'events': return this.state.events;
      case 'tags': return this.state.tags;
    }
  }

  isActive(key: FacetGroup['key'], value: string): boolean {
    return this.getActiveValues(key).includes(value);
  }

  toggle(key: FacetGroup['key'], value: string): void {
    this.state.toggleFacet(key, value);
  }
}
