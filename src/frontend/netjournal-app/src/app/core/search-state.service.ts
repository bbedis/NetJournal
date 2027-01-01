import { Injectable, signal } from '@angular/core';
import { SearchResult } from '../shared/models/article.model';
import { ArticleSearchQuery } from '../shared/models/search-query.model';

@Injectable({ providedIn: 'root' })
export class SearchStateService {
  private readonly _query = signal('');
  private readonly _companies = signal<string[]>([]);
  private readonly _persons = signal<string[]>([]);
  private readonly _countries = signal<string[]>([]);
  private readonly _cities = signal<string[]>([]);
  private readonly _events = signal<string[]>([]);
  private readonly _tags = signal<string[]>([]);
  // Date drilldown (year → month → day, UTC). Child levels are always cleared
  // when their parent changes, so the emitted triple is always coherent.
  private readonly _year = signal<number | null>(null);
  private readonly _month = signal<number | null>(null);
  private readonly _day = signal<number | null>(null);
  private readonly _page = signal(1);
  private readonly _pageSize = signal(10);
  private readonly _results = signal<SearchResult | null>(null);
  private readonly _isLoading = signal(false);
  private readonly _isSearching = signal(false);
  // Bumped when something outside the view (the new-articles banner) asks for the current
  // query to be re-run in place. An event counter, not state: reset() deliberately leaves it.
  private readonly _refreshTick = signal(0);

  get query() { return this._query(); }
  get companies() { return this._companies(); }
  get persons() { return this._persons(); }
  get countries() { return this._countries(); }
  get cities() { return this._cities(); }
  get events() { return this._events(); }
  get tags() { return this._tags(); }
  get year() { return this._year(); }
  get month() { return this._month(); }
  get day() { return this._day(); }
  get page() { return this._page(); }
  get pageSize() { return this._pageSize(); }
  get results() { return this._results(); }
  get isLoading() { return this._isLoading(); }
  get isSearching() { return this._isSearching(); }
  get refreshTick() { return this._refreshTick(); }

  /** Ask the mounted search view to re-run its current query (e.g. a new batch just landed). */
  requestRefresh(): void {
    this._refreshTick.update((n) => n + 1);
  }

  setQuery(value: string): void {
    this._query.set(value);
  }

  setCompanies(value: string[]): void {
    this._companies.set(value);
  }

  setPersons(value: string[]): void {
    this._persons.set(value);
  }

  setCountries(value: string[]): void {
    this._countries.set(value);
  }

  setCities(value: string[]): void {
    this._cities.set(value);
  }

  setEvents(value: string[]): void {
    this._events.set(value);
  }

  setTags(value: string[]): void {
    this._tags.set(value);
  }

  /**
   * Select (or deselect, with `null`) the year. The month and day children are
   * always cleared — a month/day only makes sense under a year, and a re-click
   * on the selected year deselects the whole branch (unified filter model).
   */
  setYear(value: number | null): void {
    this._year.set(value);
    this._month.set(null);
    this._day.set(null);
  }

  /** Select (or deselect, with `null`) the month. The day child is cleared. */
  setMonth(value: number | null): void {
    this._month.set(value);
    this._day.set(null);
  }

  setDay(value: number | null): void {
    this._day.set(value);
  }

  setPage(value: number): void {
    this._page.set(value);
  }

  setPageSize(value: number): void {
    this._pageSize.set(value);
  }

  setResults(value: SearchResult | null): void {
    this._results.set(value);
  }

  setIsLoading(value: boolean): void {
    this._isLoading.set(value);
  }

  setIsSearching(value: boolean): void {
    this._isSearching.set(value);
  }

  toggleFacet(
    type: 'companies' | 'persons' | 'countries' | 'cities' | 'events' | 'tags',
    value: string
  ): void {
    let current: string[];
    switch (type) {
      case 'companies': current = [...this._companies()]; break;
      case 'persons': current = [...this._persons()]; break;
      case 'countries': current = [...this._countries()]; break;
      case 'cities': current = [...this._cities()]; break;
      case 'events': current = [...this._events()]; break;
      case 'tags': current = [...this._tags()]; break;
    }

    const updated = current.includes(value)
      ? current.filter((v) => v !== value)
      : [...current, value];

    switch (type) {
      case 'companies': this._companies.set(updated); break;
      case 'persons': this._persons.set(updated); break;
      case 'countries': this._countries.set(updated); break;
      case 'cities': this._cities.set(updated); break;
      case 'events': this._events.set(updated); break;
      case 'tags': this._tags.set(updated); break;
    }
  }

  reset(): void {
    this._query.set('');
    this._companies.set([]);
    this._persons.set([]);
    this._countries.set([]);
    this._cities.set([]);
    this._events.set([]);
    this._tags.set([]);
    this._year.set(null);
    this._month.set(null);
    this._day.set(null);
    this._page.set(1);
    this._results.set(null);
  }

  toSearchQuery(): ArticleSearchQuery {
    const q = this._query();
    const p = this._page();
    const ps = this._pageSize();
    const y = this._year();
    const m = this._month();
    const d = this._day();
    return {
      ...(q && { query: q }),
      ...(this._companies().length > 0 && { companies: this._companies() }),
      ...(this._persons().length > 0 && { persons: this._persons() }),
      ...(this._countries().length > 0 && { countries: this._countries() }),
      ...(this._cities().length > 0 && { cities: this._cities() }),
      ...(this._events().length > 0 && { events: this._events() }),
      ...(this._tags().length > 0 && { tags: this._tags() }),
      // Date drilldown levels are only emitted when defined (0 is not valid here;
      // null means "not selected").
      ...(y !== null && { year: y }),
      ...(m !== null && { month: m }),
      ...(d !== null && { day: d }),
      page: p,
      pageSize: ps,
    };
  }
}
