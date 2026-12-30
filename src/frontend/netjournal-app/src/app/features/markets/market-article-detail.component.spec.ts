import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { TestBed } from '@angular/core/testing';
import { BehaviorSubject, of, throwError } from 'rxjs';
import { MarketArticleDetailComponent } from './market-article-detail.component';
import { MarketService } from '@core/market.service';
import { MarketArticle } from '@shared/models/market.model';
import { HeaderComponent } from '@shared/components/header/header.component';

const article = (id: string, topicKey: string, publishedAt: string): MarketArticle => ({
  id,
  topicKey,
  language: 'en',
  title: `Title ${id}`,
  body: '<p>Body</p>',
  status: 'published',
  model: 'gpt-oss:latest',
  instruments: JSON.stringify([{ symbol: topicKey.split(':')[0], name: topicKey.split(':')[0] }]),
  newsRefs: JSON.stringify([{ url: `https://example.com/${id}`, title: `Source ${id}` }]),
  publishedAt,
  regeneratingAt: null,
});

/** The article under test plus six siblings — two of them on the same ticker. */
const CORPUS: MarketArticle[] = [
  article('cur', 'NVDA:2026-12-20', '2026-12-20T09:00:00Z'),
  article('nvda-a', 'NVDA:2026-12-18', '2026-12-18T09:00:00Z'),
  article('nvda-b', 'NVDA:2026-12-22', '2026-12-22T09:00:00Z'),
  article('msft', 'MSFT:2026-12-19', '2026-12-19T09:00:00Z'),
  article('aapl', 'AAPL:2026-12-21', '2026-12-21T09:00:00Z'),
  article('goog', 'GOOG:2026-12-23', '2026-12-23T09:00:00Z'),
  article('tsm', 'TSM:2026-12-24', '2026-12-24T09:00:00Z'),
  // Oldest on purpose: it stays out of the rail so "below" has two to fill.
  article('amd', 'AMD:2026-12-17', '2026-12-17T09:00:00Z'),
];

describe('MarketArticleDetailComponent', () => {
  function render(id: string | null, article$ = of(CORPUS[0]), all$ = of(CORPUS)) {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [MarketArticleDetailComponent, HeaderComponent],
      providers: [
        {
          // The component subscribes to the params, so the stub has to be an observable —
          // a snapshot would leave paramMap undefined and the component would never load.
          provide: ActivatedRoute,
          useValue: { paramMap: of(convertToParamMap(id ? { id } : {})) },
        },
        { provide: MarketService, useValue: { getPublishedArticle: () => article$, getPublishedArticles: () => all$ } },
      ],
    });
    const fixture = TestBed.createComponent(MarketArticleDetailComponent);
    fixture.detectChanges();
    return fixture;
  }

  it('fills the right rail with five, the same ticker first', () => {
    const fixture = render('cur');
    const component = fixture.componentInstance as unknown as {
      rail(): MarketArticle[];
      below(): MarketArticle[];
    };

    expect(component.rail().map(a => a.id)).toEqual(['nvda-b', 'nvda-a', 'tsm', 'goog', 'aapl']);
  });

  it('keeps the two lists disjoint, and neither contains the article', () => {
    const component = render('cur').componentInstance as unknown as {
      rail(): MarketArticle[];
      below(): MarketArticle[];
    };

    const railIds = component.rail().map(a => a.id);
    const belowIds = component.below().map(a => a.id);

    expect(component.below().length).toBe(2);
    expect(railIds).not.toContain('cur');
    expect(belowIds.some(id => railIds.includes(id))).toBe(false);
  });

  it('keeps the rails in the article language, even though the list carries both', () => {
    // The endpoint returns every published row; the page narrows it. Without that filter an
    // English note suggests French articles, which is what a first pass did.
    const french = { ...CORPUS[1], id: 'fr-1', language: 'fr' as const, publishedAt: '2026-12-25T09:00:00Z' };
    const second = { ...CORPUS[2], id: 'fr-2', language: 'fr' as const, publishedAt: '2026-12-26T09:00:00Z' };
    const component = render('cur', of(CORPUS[0]), of([CORPUS[0], french, second, ...CORPUS.slice(3)]))
      .componentInstance as unknown as { rail(): MarketArticle[]; below(): MarketArticle[] };

    const rail = component.rail();
    expect(rail.length).toBeGreaterThan(0);
    expect(rail.every(a => a.language === 'en')).toBe(true);
    expect(component.below().every(a => a.language === 'en')).toBe(true);
  });

  it('reloads when only the :id changes, which is what a rail click does', () => {
    // Angular reuses the component for a param-only navigation. Reading a snapshot left the
    // previous article on screen under a new URL — the link worked but looked dead.
    const params = new BehaviorSubject(convertToParamMap({ id: 'cur' }));
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [MarketArticleDetailComponent, HeaderComponent],
      providers: [
        { provide: ActivatedRoute, useValue: { paramMap: params.asObservable() } },
        {
          provide: MarketService,
          useValue: {
            getPublishedArticle: (id: string) =>
              of(CORPUS.find(a => a.id === id) ?? CORPUS[0]),
            getPublishedArticles: () => of(CORPUS),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(MarketArticleDetailComponent);
    fixture.detectChanges();

    const component = fixture.componentInstance as unknown as { article(): MarketArticle | null };
    expect(component.article()?.id).toBe('cur');

    params.next(convertToParamMap({ id: 'msft' }));
    fixture.detectChanges();

    expect(component.article()?.id).toBe('msft');
  });

  it('reads a 404 as not-found instead of surfacing an error', () => {
    const fixture = render('cur', throwError(() => ({ status: 404 })));
    const component = fixture.componentInstance as unknown as { notFound(): boolean; loading(): boolean };

    expect(component.notFound()).toBe(true);
    expect(component.loading()).toBe(false);
  });

  it('still shows the article when only the rail corpus fails', () => {
    const fixture = render('cur', of(CORPUS[0]), throwError(() => new Error('down')));
    const component = fixture.componentInstance as unknown as {
      article(): MarketArticle | null;
      rail(): MarketArticle[];
      notFound(): boolean;
    };

    expect(component.article()?.id).toBe('cur');
    expect(component.notFound()).toBe(false);
    expect(component.rail()).toEqual([]);
  });
});