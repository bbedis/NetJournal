import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { ArticleService } from './article.service';
import { Article, SearchResult } from '../shared/models/article.model';
import { ArticleSearchQuery } from '../shared/models/search-query.model';

describe('ArticleService', () => {
  let service: ArticleService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [
        ArticleService,
        provideHttpClient(withXhr()),
        provideHttpClientTesting()
      ]
    });
    service = TestBed.inject(ArticleService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should be created', () => {
    expect(service).toBeTruthy();
  });

  describe('search()', () => {
    const fakeResult: SearchResult = {
      hits: [{
        id: '00000000-0000-0000-0000-000000000001',
        title: 'Test Article',
        content: 'Content',
        url: 'http://example.com',
        sourceName: 'Source',
        sourceType: 'rss',
        publishedAt: '2026-06-01T00:00:00Z',
        collectedAt: '2026-06-01T01:00:00Z',
        status: 'indexed',
        createdAt: '2026-06-01T01:00:00Z',
        updatedAt: '2026-06-01T01:00:00Z',
        metadata: { Tags: ['tag1'] },
      }],
      total: 1,
      facets: { companies: [], persons: [], countries: [], cities: [], events: [], tags: [] }
    };

    it('should POST the search request body', () => {
      const query: ArticleSearchQuery = { query: 'test', page: 1, pageSize: 20 };

      service.search(query).subscribe(result => {
        expect(result.hits.length).toBe(1);
        expect(result.total).toBe(1);
      });

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/search'));
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual(query);
      req.flush(fakeResult);
    });

    it('should include company filters in the search body', () => {
      const query: ArticleSearchQuery = { companies: ['Apple', 'Google'], page: 1, pageSize: 20 };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/search'));
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual(query);
      req.flush(fakeResult);
    });

    it('should include the date drilldown levels in the search body', () => {
      const query: ArticleSearchQuery = { year: 2026, month: 6, day: 15, page: 1, pageSize: 20 };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/search'));
      expect(req.request.body).toEqual(query);
      req.flush(fakeResult);
    });

    it('should include all facet filters and paging in the search body', () => {
      const query: ArticleSearchQuery = {
        query: 'test',
        companies: ['Apple'],
        persons: ['John'],
        countries: ['US'],
        cities: ['NYC'],
        events: ['Election'],
        tags: ['tech'],
        page: 2,
        pageSize: 10,
      };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/search'));
      expect(req.request.body).toEqual(query);
      req.flush(fakeResult);
    });

    it('should send the backend paging defaults when no filters are set', () => {
      const query: ArticleSearchQuery = { page: 1, pageSize: 20 };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/search'));
      expect(req.request.body).toEqual({ page: 1, pageSize: 20 });
      req.flush(fakeResult);
    });
  });

  describe('getById()', () => {
    const fakeArticle: Article = {
      id: '00000000-0000-0000-0000-000000000042',
      title: 'Detail Article',
      content: 'Full content here',
      url: 'http://example.com/article',
      sourceName: 'TechCrunch',
      sourceType: 'rss',
      publishedAt: '2026-06-01T00:00:00Z',
      collectedAt: '2026-06-01T01:00:00Z',
      status: 'indexed',
      metadata: {},
      createdAt: '2026-06-01T01:00:00Z',
      updatedAt: '2026-06-01T01:00:00Z',
    };

    it('should GET single article by id', () => {
      const id = '00000000-0000-0000-0000-000000000042';
      service.getById(id).subscribe(article => {
        expect(article.id).toBe(id);
        expect(article.title).toBe('Detail Article');
      });

      const req = httpMock.expectOne(r => r.url.endsWith(`/api/articles/${id}`));
      expect(req.request.method).toBe('GET');
      req.flush(fakeArticle);
    });
  });
});
