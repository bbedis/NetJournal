import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient } from '@angular/common/http';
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
        provideHttpClient(),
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
        id: '1',
        title: 'Test Article',
        content: 'Content',
        url: 'http://example.com',
        sourceName: 'Source',
        sourceType: 'rss',
        publishedAt: '2026-06-01T00:00:00Z',
        collectedAt: '2026-06-01T01:00:00Z',
        status: 'indexed',
        metadata: {},
        tags: ['tag1'],
      }],
      total: 1,
      facets: { companies: [], persons: [], countries: [], cities: [], events: [], tags: [] }
    };

    it('should GET articles with query params', () => {
      const query: ArticleSearchQuery = { query: 'test', page: 1, pageSize: 20 };

      service.search(query).subscribe(result => {
        expect(result.hits.length).toBe(1);
        expect(result.total).toBe(1);
      });

      const req = httpMock.expectOne((request) => {
        return request.url.includes('/api/articles') &&
               request.params.get('query') === 'test' &&
               request.params.get('page') === '1' &&
               request.params.get('pageSize') === '20';
      });
      expect(req.request.method).toBe('GET');
      req.flush(fakeResult);
    });

    it('should include company filter params when provided', () => {
      const query: ArticleSearchQuery = { companies: ['Apple', 'Google'], page: 1, pageSize: 20 };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles'));
      expect(req.request.params.get('companies')).toBe('Apple,Google');
      expect(req.request.params.get('query')).toBeNull();
      req.flush(fakeResult);
    });

    it('should include date filter params when provided', () => {
      const query: ArticleSearchQuery = { fromDate: '2026-01-01', toDate: '2026-06-01', page: 1, pageSize: 20 };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles'));
      expect(req.request.params.get('fromDate')).toBe('2026-01-01');
      expect(req.request.params.get('toDate')).toBe('2026-06-01');
      req.flush(fakeResult);
    });

    it('should include all facet params when provided', () => {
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

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles'));
      expect(req.request.params.get('query')).toBe('test');
      expect(req.request.params.get('companies')).toBe('Apple');
      expect(req.request.params.get('persons')).toBe('John');
      expect(req.request.params.get('countries')).toBe('US');
      expect(req.request.params.get('cities')).toBe('NYC');
      expect(req.request.params.get('events')).toBe('Election');
      expect(req.request.params.get('tags')).toBe('tech');
      expect(req.request.params.get('page')).toBe('2');
      expect(req.request.params.get('pageSize')).toBe('10');
      req.flush(fakeResult);
    });

    it('should exclude empty optional params', () => {
      const query: ArticleSearchQuery = { page: 1, pageSize: 20 };

      service.search(query).subscribe();

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles'));
      expect(req.request.params.get('query')).toBeNull();
      expect(req.request.params.get('companies')).toBeNull();
      expect(req.request.params.get('persons')).toBeNull();
      req.flush(fakeResult);
    });
  });

  describe('getById()', () => {
    const fakeArticle: Article = {
      id: '42',
      title: 'Detail Article',
      content: 'Full content here',
      url: 'http://example.com/article',
      sourceName: 'TechCrunch',
      sourceType: 'rss',
      publishedAt: '2026-06-01T00:00:00Z',
      collectedAt: '2026-06-01T01:00:00Z',
      status: 'indexed',
      metadata: {},
    };

    it('should GET single article by id', () => {
      service.getById('42').subscribe(article => {
        expect(article.id).toBe('42');
        expect(article.title).toBe('Detail Article');
      });

      const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/42'));
      expect(req.request.method).toBe('GET');
      req.flush(fakeArticle);
    });
  });
});
