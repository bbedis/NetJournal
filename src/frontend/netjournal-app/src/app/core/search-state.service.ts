import { Injectable, signal } from '@angular/core';
import { SearchResult } from '../shared/models/article.model';

@Injectable({ providedIn: 'root' })
export class SearchStateService {
  private readonly _query = signal('');
  private readonly _companies = signal<string[]>([]);
  private readonly _persons = signal<string[]>([]);
  private readonly _countries = signal<string[]>([]);
  private readonly _cities = signal<string[]>([]);
  private readonly _events = signal<string[]>([]);
  private readonly _tags = signal<string[]>([]);
  private readonly _fromDate = signal<string | null>(null);
  private readonly _toDate = signal<string | null>(null);
  private readonly _page = signal(1);
  private readonly _pageSize = signal(20);
  private readonly _results = signal<SearchResult | null>(null);
  private readonly _isLoading = signal(false);
  private readonly _isSearching = signal(false);

  get query() { return this._query(); }
  get companies() { return this._companies(); }
  get persons() { return this._persons(); }
  get countries() { return this._countries(); }
  get cities() { return this._cities(); }
  get events() { return this._events(); }
  get tags() { return this._tags(); }
  get fromDate() { return this._fromDate(); }
  get toDate() { return this._toDate(); }
  get page() { return this._page(); }
  get pageSize() { return this._pageSize(); }
  get results() { return this._results(); }
  get isLoading() { return this._isLoading(); }
  get isSearching() { return this._isSearching(); }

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

  setFromDate(value: string | null): void {
    this._fromDate.set(value);
  }

  setToDate(value: string | null): void {
    this._toDate.set(value);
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
    this._fromDate.set(null);
    this._toDate.set(null);
    this._page.set(1);
    this._results.set(null);
  }

  toSearchQuery(): {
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
  } {
    const q = this._query();
    const p = this._page();
    const ps = this._pageSize();
    return {
      ...(q && { query: q }),
      ...(this._companies().length > 0 && { companies: this._companies() }),
      ...(this._persons().length > 0 && { persons: this._persons() }),
      ...(this._countries().length > 0 && { countries: this._countries() }),
      ...(this._cities().length > 0 && { cities: this._cities() }),
      ...(this._events().length > 0 && { events: this._events() }),
      ...(this._tags().length > 0 && { tags: this._tags() }),
      ...(this._fromDate() && { fromDate: this._fromDate()! }),
      ...(this._toDate() && { toDate: this._toDate()! }),
      page: p,
      pageSize: ps,
    };
  }
}
