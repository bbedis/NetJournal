import { TestBed } from '@angular/core/testing';
import { SearchStateService } from './search-state.service';
import { SearchResult } from '../shared/models/article.model';

describe('SearchStateService', () => {
  let service: SearchStateService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(SearchStateService);
  });

  afterEach(() => {
    service.reset();
  });

  it('should be created', () => {
    expect(service).toBeTruthy();
  });

  it('should have correct default values', () => {
    expect(service.query).toBe('');
    expect(service.companies).toEqual([]);
    expect(service.persons).toEqual([]);
    expect(service.countries).toEqual([]);
    expect(service.cities).toEqual([]);
    expect(service.events).toEqual([]);
    expect(service.tags).toEqual([]);
    expect(service.fromDate).toBeNull();
    expect(service.toDate).toBeNull();
    expect(service.page).toBe(1);
    expect(service.pageSize).toBe(20);
    expect(service.results).toBeNull();
    expect(service.isLoading).toBe(false);
    expect(service.isSearching).toBe(false);
  });

  describe('setQuery()', () => {
    it('should update query value', () => {
      service.setQuery('test query');
      expect(service.query).toBe('test query');
    });
  });

  describe('setCompanies()', () => {
    it('should update companies', () => {
      service.setCompanies(['Apple', 'Google']);
      expect(service.companies).toEqual(['Apple', 'Google']);
    });
  });

  describe('toggleFacet()', () => {
    it('should add value when not present', () => {
      service.setCompanies([]);
      service.toggleFacet('companies', 'Apple');
      expect(service.companies).toEqual(['Apple']);
    });

    it('should remove value when already present', () => {
      service.setCompanies(['Apple']);
      service.toggleFacet('companies', 'Apple');
      expect(service.companies).toEqual([]);
    });

    it('should add value when not present for persons', () => {
      service.setPersons([]);
      service.toggleFacet('persons', 'John');
      expect(service.persons).toEqual(['John']);
    });

    it('should handle multiple toggles on same facet', () => {
      service.setCompanies([]);
      service.toggleFacet('companies', 'Apple');
      service.toggleFacet('companies', 'Google');
      expect(service.companies).toEqual(['Apple', 'Google']);
      service.toggleFacet('companies', 'Apple');
      expect(service.companies).toEqual(['Google']);
    });

    it('should not duplicate existing values', () => {
      service.setCompanies(['Apple']);
      service.toggleFacet('companies', 'Apple');
      expect(service.companies).toEqual([]);
      expect(service.companies.length).toBe(0);
    });
  });

  describe('setResults()', () => {
    it('should store search results', () => {
      const fakeResult: SearchResult = {
        hits: [{
          id: '00000000-0000-0000-0000-000000000001',
          title: 'Test',
          content: 'Content',
          url: 'http://example.com',
          sourceName: 'Source',
          sourceType: 'rss',
          publishedAt: '2026-06-01T00:00:00Z',
          collectedAt: '2026-06-01T01:00:00Z',
          status: 'indexed',
          metadata: {},
          createdAt: '2026-06-01T01:00:00Z',
          updatedAt: '2026-06-01T01:00:00Z',
        }],
        total: 1,
        facets: { companies: [], persons: [], countries: [], cities: [], events: [], tags: [] }
      };
      service.setResults(fakeResult);
      expect(service.results).toEqual(fakeResult);
    });
  });

  describe('setIsLoading()', () => {
    it('should toggle loading state', () => {
      service.setIsLoading(true);
      expect(service.isLoading).toBe(true);
      service.setIsLoading(false);
      expect(service.isLoading).toBe(false);
    });
  });

  describe('setPage()', () => {
    it('should update page number', () => {
      service.setPage(5);
      expect(service.page).toBe(5);
    });
  });

  describe('setPageSize()', () => {
    it('should update page size', () => {
      service.setPageSize(50);
      expect(service.pageSize).toBe(50);
    });
  });

  describe('reset()', () => {
    it('should reset all state to defaults', () => {
      service.setQuery('test');
      service.setCompanies(['Apple']);
      service.setPersons(['John']);
      service.setResults({ hits: [], total: 0, facets: { companies: [], persons: [], countries: [], cities: [], events: [], tags: [] } });
      service.setPage(3);

      service.reset();

      expect(service.query).toBe('');
      expect(service.companies).toEqual([]);
      expect(service.persons).toEqual([]);
      expect(service.results).toBeNull();
      expect(service.page).toBe(1);
    });
  });

  describe('toSearchQuery()', () => {
    it('should return query only with page and pageSize', () => {
      const query = service.toSearchQuery();
      expect(query).toEqual({ page: 1, pageSize: 20 });
    });

    it('should include query string when set', () => {
      service.setQuery('test');
      const query = service.toSearchQuery();
      expect(query.query).toBe('test');
    });

    it('should include companies when set', () => {
      service.setCompanies(['Apple']);
      const query = service.toSearchQuery();
      expect(query.companies).toEqual(['Apple']);
    });

    it('should exclude empty arrays from result', () => {
      const query = service.toSearchQuery();
      expect(query.companies).toBeUndefined();
      expect(query.persons).toBeUndefined();
      expect(query.tags).toBeUndefined();
    });

    it('should include date filters when set', () => {
      service.setFromDate('2026-01-01');
      service.setToDate('2026-06-01');
      const query = service.toSearchQuery();
      expect(query.fromDate).toBe('2026-01-01');
      expect(query.toDate).toBe('2026-06-01');
    });
  });
});

// Helper to safely read signal for assertion after reset
function cycleDetect(obj: SearchStateService, key: 'results'): unknown {
  return (obj as any)[key === 'results' ? '_results' : key] ? undefined : null;
}
