import { ComponentFixture, TestBed } from '@angular/core/testing';
import { SearchFiltersComponent } from './search-filters.component';
import { SearchStateService } from '../../../core/search-state.service';
import { SearchResult } from '../../models/article.model';

describe('SearchFiltersComponent', () => {
  let component: SearchFiltersComponent;
  let fixture: ComponentFixture<SearchFiltersComponent>;
  let state: SearchStateService;

  const fakeResult: SearchResult = {
    hits: [],
    total: 5,
    facets: {
      companies: ['Apple', 'Google', 'Microsoft'],
      persons: ['John Doe', 'Jane Smith'],
      countries: ['US', 'UK'],
      cities: ['NYC', 'London'],
      events: ['Election', 'Summit'],
      tags: ['tech', 'finance', 'politics'],
    }
  };

  beforeEach(async () => {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [SearchFiltersComponent],
      providers: [SearchStateService],
    }).compileComponents();

    fixture = TestBed.createComponent(SearchFiltersComponent);
    component = fixture.componentInstance;
    state = TestBed.inject(SearchStateService);
  });

  afterEach(() => {
    state.reset();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('should have 6 facet groups', () => {
    expect(component.groups.length).toBe(6);
    const keys = component.groups.map(g => g.key);
    expect(keys).toContain('companies');
    expect(keys).toContain('persons');
    expect(keys).toContain('countries');
    expect(keys).toContain('cities');
    expect(keys).toContain('events');
    expect(keys).toContain('tags');
  });

  it('should return empty facet values when no results', () => {
    state.setResults(null);
    const values = component.getFacetValues('companies');
    expect(values).toEqual([]);
  });

  it('should return facet values from results', () => {
    state.setResults(fakeResult);
    const values = component.getFacetValues('companies');
    expect(values).toEqual(['Apple', 'Google', 'Microsoft']);
  });

  it('should return correct active values', () => {
    state.setCompanies(['Apple']);
    state.setPersons(['John Doe']);
    expect(component.getActiveValues('companies')).toEqual(['Apple']);
    expect(component.getActiveValues('persons')).toEqual(['John Doe']);
  });

  it('should return correct isActive status', () => {
    state.setCompanies(['Apple']);
    expect(component.isActive('companies', 'Apple')).toBe(true);
    expect(component.isActive('companies', 'Google')).toBe(false);
  });

  it('should toggle facet values', () => {
    state.setCompanies([]);
    component.toggle('companies', 'Apple');
    expect(state.companies).toEqual(['Apple']);

    component.toggle('companies', 'Apple');
    expect(state.companies).toEqual([]);
  });

  it('should add to existing active values on toggle', () => {
    state.setCompanies(['Apple']);
    component.toggle('companies', 'Google');
    expect(state.companies).toContain('Apple');
    expect(state.companies).toContain('Google');
  });
});
