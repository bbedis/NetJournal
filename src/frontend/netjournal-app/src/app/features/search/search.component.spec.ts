import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { RouterTestingHarness } from '@angular/router/testing';
import { FormControl } from '@angular/forms';
import { vi } from 'vitest';
import { SearchComponent } from './search.component';
import { ArticleService } from '@core/article.service';
import { SearchStateService } from '@core/search-state.service';
import { errorInterceptor } from '@core/interceptors/error.interceptor';
import { Article, SearchResult } from '../../shared/models/article.model';
import { SearchFiltersComponent } from '../../shared/components/search-filters/search-filters.component';
import { ArticleCardComponent } from '../../shared/components/article-card/article-card.component';
import { DateDrilldownComponent } from '../../shared/components/date-drilldown/date-drilldown.component';

describe('SearchComponent', () => {
  let component: SearchComponent;
  let fixture: ComponentFixture<SearchComponent>;
  let httpMock: HttpTestingController;
  let state: SearchStateService;
  let articleService: ArticleService;

  const fakeResult: SearchResult = {
    hits: [{
      id: '00000000-0000-0000-0000-000000000001',
      title: 'Test Article',
      content: 'Test content',
      url: 'http://example.com',
      sourceName: 'TestSource',
      sourceType: 'rss',
      publishedAt: '2026-06-01T00:00:00Z',
      collectedAt: '2026-06-01T01:00:00Z',
      status: 'indexed',
      metadata: {},
      createdAt: '2026-06-01T01:00:00Z',
      updatedAt: '2026-06-01T01:00:00Z',
    }],
    total: 1,
    facets: { companies: ['Apple'], persons: [], countries: [], cities: [], events: [], tags: [] }
  };

  beforeEach(async () => {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [
        SearchComponent,
        SearchFiltersComponent,
        ArticleCardComponent,
        DateDrilldownComponent,
      ],
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        SearchStateService,
        ArticleService,
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(SearchComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
    state = TestBed.inject(SearchStateService);
    articleService = TestBed.inject(ArticleService);
    fixture.detectChanges();
  });

  afterEach(() => {
    httpMock.verify();
    state.reset();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('should have a search control', () => {
    expect(component.searchControl).toBeTruthy();
    expect(component.searchControl.value).toBe('');
  });

  it('should display loading spinner when isLoading is true', () => {
    state.setIsLoading(true);
    fixture.detectChanges();

    const spinner = fixture.nativeElement.querySelector('mat-progress-spinner');
    expect(spinner).toBeTruthy();

    const loadingText = fixture.nativeElement.querySelector('.loading-state span');
    expect(loadingText?.textContent).toContain('Searching');
  });

  it('should display empty state when no results and query exists', () => {
    state.setQuery('nonexistent');
    state.setResults({ hits: [], total: 0, facets: { companies: [], persons: [], countries: [], cities: [], events: [], tags: [] } });
    fixture.detectChanges();

    const emptyState = fixture.nativeElement.querySelector('.empty-state');
    expect(emptyState).toBeTruthy();
  });

  it('should display results when available', () => {
    state.setResults(fakeResult);
    fixture.detectChanges();

    const cards = fixture.nativeElement.querySelectorAll('app-article-card');
    expect(cards.length).toBe(1);
  });

  it('should call articleService.search on searchControl value changes', () => {
    vi.useFakeTimers();
    const searchSpy = spyOn(articleService, 'search').and.returnValue({
      subscribe: (cb: any) => { cb.next(fakeResult); return { unsubscribe: () => {} }; },
    } as any);

    component.searchControl.setValue('test query');
    vi.advanceTimersByTime(300);

    expect(searchSpy).toHaveBeenCalled();
    expect(searchSpy).toHaveBeenCalledWith(jasmine.objectContaining({
      query: 'test query',
      page: 1,
    }));
    vi.useRealTimers();
  });

  it('should navigate to article detail on viewArticle', async () => {
    const harness = await RouterTestingHarness.create();
    const navigateSpy = spyOn(TestBed.inject(Router), 'navigate');

    const article: Article = {
      id: '00000000-0000-0000-0000-000000000042',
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
    };
    component.viewArticle(article);

    expect(navigateSpy).toHaveBeenCalledWith(['/article', '00000000-0000-0000-0000-000000000042']);
  });

  it('should clear all filters on clearFilters', () => {
    state.setQuery('test');
    state.setCompanies(['Apple']);
    state.setPage(3);

    component.clearFilters();

    expect(state.query).toBe('');
    expect(state.companies).toEqual([]);
    expect(state.page).toBe(1);
    expect(component.searchControl.value).toBe('');
  });

  it('should not show results when loading', () => {
    state.setIsLoading(true);
    state.setResults(fakeResult);
    fixture.detectChanges();

    const loadingState = fixture.nativeElement.querySelector('.loading-state');
    expect(loadingState).toBeTruthy();
  });

  describe('date drilldown wiring', () => {
    // The search page owns the re-fire: clicking a date node only writes the
    // shared state, and a dedicated effect re-runs the search. We spy on
    // ArticleService.search (no real HTTP) and read its captured queries.
    // A vi spy is used for reliable last-call capture (jasmine's
    // `spy.calls.mostRecent()` is unreliable in this compat layer).
    const fakeObs = () =>
      ({
        subscribe: (cb: any) => { cb.next(fakeResult); return { unsubscribe: () => {} }; },
      }) as any;

    it('should render the date drilldown tree in the filters panel', () => {
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('app-date-drilldown')).toBeTruthy();
    });

    it('should re-search with year when a year level is selected', () => {
      const spy = vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      fixture.detectChanges();
      const last = spy.mock.calls.at(-1)![0];
      expect(last.year).toBe(2026);
    });

    it('should re-search with year + month when a month is selected', () => {
      const spy = vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      fixture.detectChanges();
      state.setMonth(6);
      fixture.detectChanges();
      const last = spy.mock.calls.at(-1)![0];
      expect(last.year).toBe(2026);
      expect(last.month).toBe(6);
    });

    it('should re-search with year + month + day when a day is selected', () => {
      const spy = vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      fixture.detectChanges();
      state.setMonth(6);
      fixture.detectChanges();
      state.setDay(15);
      fixture.detectChanges();
      const last = spy.mock.calls.at(-1)![0];
      expect(last.year).toBe(2026);
      expect(last.month).toBe(6);
      expect(last.day).toBe(15);
    });

    it('should fire exactly one search per level change', () => {
      const spy = vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      fixture.detectChanges();
      expect(spy.mock.calls.length).toBe(1);
    });

    it('should re-search when a selected year is deselected (cascade clears month + day)', () => {
      const spy = vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      state.setMonth(6);
      fixture.detectChanges();
      state.setYear(null);
      fixture.detectChanges();
      const last = spy.mock.calls.at(-1)![0];
      expect(last.year).toBeUndefined();
      expect(last.month).toBeUndefined();
      expect(last.day).toBeUndefined();
    });

    it('should reflect the countries facet in the countries getter', () => {
      // Spy so the facet effect's re-search does not open a real HTTP request.
      vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setCountries(['France', 'Belgium']);
      fixture.detectChanges();
      expect(component.countries).toEqual(['France', 'Belgium']);
    });

    it('should show the clear-all button when a date level is active', () => {
      // Spy so the date effect's re-search does not open a real HTTP request.
      vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.clear-all-btn')).toBeTruthy();
    });

    it('clearFilters() resets the date drilldown levels', () => {
      vi.spyOn(articleService, 'search').mockReturnValue(fakeObs());
      state.setYear(2026);
      state.setMonth(6);
      state.setDay(15);
      component.clearFilters();
      expect(state.year).toBeNull();
      expect(state.month).toBeNull();
      expect(state.day).toBeNull();
    });
  });
});
