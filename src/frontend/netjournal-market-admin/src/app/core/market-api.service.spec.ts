import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { MarketApiService } from './market-api.service';
import {
  providerFixture,
  instrumentFixture,
  quoteFixture,
  runFixture,
  articleFixture,
} from './market-fixtures';

describe('MarketApiService', () => {
  let service: MarketApiService;
  let httpMock: HttpTestingController;
  const base = 'http://localhost:5001';

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), MarketApiService],
    });
    service = TestBed.inject(MarketApiService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('getProviders hits /api/market/providers', () => {
    const providers = [providerFixture()];
    service.getProviders().subscribe((res) => expect(res).toEqual(providers));
    const req = httpMock.expectOne(`${base}/api/market/providers`);
    expect(req.request.method).toBe('GET');
    req.flush(providers);
  });

  it('updateProvider PUTs the request body', () => {
    const provider = providerFixture({ enabled: false });
    service.updateProvider(provider.id, provider).subscribe();
    const req = httpMock.expectOne(`${base}/api/market/providers/${provider.id}`);
    expect(req.request.method).toBe('PUT');
    expect(req.request.body.enabled).toBe(false);
    req.flush(provider);
  });

  it('testInstrument POSTs /instruments/{id}/test', () => {
    const instrument = instrumentFixture();
    service.testInstrument(instrument.id).subscribe();
    const req = httpMock.expectOne(`${base}/api/market/instruments/${instrument.id}/test`);
    expect(req.request.method).toBe('POST');
    req.flush(quoteFixture());
  });

  it('getQuotes nests under the instrument and passes from/to', () => {
    const quotes = [quoteFixture()];
    service.getQuotes('inst-1', '2026-12-01', '2026-12-17').subscribe((res) =>
      expect(res).toEqual(quotes)
    );
    const req = httpMock.expectOne(
      (r) => r.url === `${base}/api/market/instruments/inst-1/quotes`
    );
    expect(req.request.params.get('from')).toBe('2026-12-01');
    expect(req.request.params.get('to')).toBe('2026-12-17');
    req.flush(quotes);
  });

  it('getRuns hits /api/market/runs', () => {
    const runs = [runFixture()];
    service.getRuns().subscribe((res) => expect(res).toEqual(runs));
    httpMock.expectOne(`${base}/api/market/runs`).flush(runs);
  });

  it('triggerCollect POSTs /api/market/collect/trigger', () => {
    service.triggerCollect().subscribe();
    const req = httpMock.expectOne(`${base}/api/market/collect/trigger`);
    expect(req.request.method).toBe('POST');
    req.flush({});
  });

  it('getArticles sends no status filter (backend has none)', () => {
    const articles = [articleFixture()];
    service.getArticles().subscribe((res) => expect(res).toEqual(articles));
    const req = httpMock.expectOne(`${base}/api/market/articles`);
    expect(req.request.params.keys()).toEqual([]);
    req.flush(articles);
  });

  it('publishArticle / rejectArticle POST the review endpoints', () => {
    const article = articleFixture();
    service.publishArticle(article.id).subscribe();
    httpMock
      .expectOne(`${base}/api/market/articles/${article.id}/publish`)
      .flush(article);

    service.rejectArticle(article.id).subscribe();
    httpMock
      .expectOne(`${base}/api/market/articles/${article.id}/reject`)
      .flush(article);
  });

  it('regenerateArticle POSTs the rewrite endpoint', () => {
    const article = articleFixture();

    service.regenerateArticle(article.id).subscribe();
    httpMock
      .expectOne(`${base}/api/market/articles/${article.id}/regenerate`)
      .flush(article);
  });
});