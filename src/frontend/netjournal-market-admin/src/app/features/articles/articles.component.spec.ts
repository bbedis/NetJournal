import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';
import { vi, type Mock } from 'vitest';
import { ArticlesComponent } from './articles.component';
import { articleFixture, instrumentFixture, quoteFixture } from '../../core/market-fixtures';

describe('ArticlesComponent', () => {
  let component: ArticlesComponent;
  let fixture: ComponentFixture<ArticlesComponent>;
  let httpMock: HttpTestingController;
  let dialogOpen: Mock;
  const base = 'http://localhost:5001';
  const EN_ID = '55555555-5555-5555-5555-555555555555';
  const FR_ID = 'b';

  beforeEach(async () => {
    dialogOpen = vi.fn().mockReturnValue({ afterClosed: () => of(true) });

    await TestBed.configureTestingModule({
      imports: [ArticlesComponent],
      providers: [
        provideHttpClient(withXhr()),
        provideHttpClientTesting(),
        { provide: MatDialog, useValue: { open: dialogOpen } },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(ArticlesComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  /**
   * Flushes the article list AND the instrument lookup that follows it. Answering with no
   * instruments leaves every move uncomputable, which is what the pre-existing specs assume.
   */
  const loadArticles = (
    articles: ReturnType<typeof articleFixture>[],
    instruments: ReturnType<typeof instrumentFixture>[] = [],
  ) => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/articles`).flush(articles);
    httpMock.expectOne(`${base}/api/market/instruments`).flush(instruments);
  };

  it('counts the open drafts for the page header', () => {
    loadArticles([
      articleFixture(),
      articleFixture({ id: 'b', status: 'published', publishedAt: '2026-12-17T07:00:00Z' }),
      articleFixture({ id: 'c', status: 'rejected' }),
    ]);

    expect(component.drafts().map((a) => a.id)).toEqual(['55555555-5555-5555-5555-555555555555']);
  });

  it('filters by status, language and search text', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr' }),
      articleFixture({ id: 'c', topicKey: 'XAU:2026-12-17', language: 'en', status: 'published' }),
    ]);

    component.languageFilter.set('fr');
    expect(component.filtered().map((a) => a.id)).toEqual(['b']);

    component.languageFilter.set('');
    component.statusFilter.set('published');
    expect(component.filtered().map((a) => a.id)).toEqual(['c']);

    component.statusFilter.set('');
    component.search.set('oil');
    expect(component.filtered().length).toBe(3);
    component.search.set('xau');
    expect(component.filtered().map((a) => a.id)).toEqual(['c']);
  });

  it('openEdit opens the review dialog and reloads after a save', () => {
    loadArticles([articleFixture()]);
    const row = component.topics()[0];

    component.openEdit(row);

    expect(dialogOpen).toHaveBeenCalled();
    // afterClosed(true) → the list reloads
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);
    expect(component.articles()).toEqual([]);
  });

  it('puts the two languages of a topic on one row', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr' }),
      articleFixture({ id: 'c', topicKey: 'XAU:2026-12-17', language: 'en', status: 'published' }),
    ]);

    expect(component.topics().map((t) => t.topicKey)).toEqual([
      'BZ.F:2026-12-17',
      'XAU:2026-12-17',
    ]);
    expect(component.topics()[0].byLanguage['en']?.id).toBe(
      '55555555-5555-5555-5555-555555555555',
    );
    expect(component.topics()[0].byLanguage['fr']?.id).toBe('b');
    expect(component.topics()[1].byLanguage['fr']).toBeUndefined();
  });

  it('hands every language of the topic to the dialog', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr' }),
    ]);

    component.openEdit(component.topics()[0]);

    const data = dialogOpen.mock.calls[0][1].data;
    expect(data.articles.map((a: { language: string }) => a.language)).toEqual(['en', 'fr']);
    expect(data.topicKey).toBe('BZ.F:2026-12-17');

    // The mocked dialog closes at once, so the reload it triggers is already in flight.
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);
  });

  it('shows an em dash for a move it cannot compute', () => {
    // No instrument carries the symbol, so there is nothing to read a close from.
    loadArticles([articleFixture({ topicKey: 'HSBA.L:2026-12-30', language: 'en' })]);

    expect(component.topics()[0].movePct).toBeNull();
    expect(component.moveLabel(component.topics()[0])).toBe('—');
  });

  it('computes the session move from the closes it fetched', () => {
    loadArticles(
      [articleFixture({ topicKey: 'HSBA.L:2026-12-30', language: 'en' })],
      [instrumentFixture({ id: 'inst-1', symbol: 'HSBA.L' })],
    );

    httpMock
      .expectOne((req) => req.url.endsWith('/instruments/inst-1/quotes'))
      .flush([
        quoteFixture({ instrumentId: 'inst-1', quoteDate: '2026-12-29', close: 12.154 }),
        quoteFixture({ instrumentId: 'inst-1', quoteDate: '2026-12-30', close: 12.17 }),
      ]);

    expect(component.topics()[0].movePct).toBeCloseTo(0.1316, 3);
    expect(component.moveLabel(component.topics()[0])).toBe('+0.13%');
  });

  it('never re-fetches the closes of a symbol it already holds', () => {
    loadArticles(
      [articleFixture({ topicKey: 'HSBA.L:2026-12-30', language: 'en' })],
      [instrumentFixture({ id: 'inst-1', symbol: 'HSBA.L' })],
    );
    httpMock.expectOne((req) => req.url.endsWith('/quotes')).flush([]);

    // A second load — what a publish or a realtime push triggers — must not ask again.
    component.load();
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);
    httpMock.expectNone((req) => req.url.endsWith('/quotes'));
  });

  it('publish reaches every draft of the topic and reloads', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr' }),
    ]);

    component.publish(component.topics()[0]);
    httpMock.expectOne(`${base}/api/market/articles/${EN_ID}/publish`).flush(articleFixture());
    httpMock.expectOne(`${base}/api/market/articles/${FR_ID}/publish`).flush(articleFixture());
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);

    expect(component.articles()).toEqual([]);
  });

  it('reject reaches every draft of the topic and reloads', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr' }),
    ]);

    component.reject(component.topics()[0]);
    httpMock.expectOne(`${base}/api/market/articles/${EN_ID}/reject`).flush(articleFixture());
    httpMock.expectOne(`${base}/api/market/articles/${FR_ID}/reject`).flush(articleFixture());
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);

    expect(component.articles()).toEqual([]);
  });

  it('skips a published language when the decision fans out', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr', status: 'published' }),
    ]);

    component.publish(component.topics()[0]);
    httpMock.expectOne(`${base}/api/market/articles/${EN_ID}/publish`).flush(articleFixture());
    httpMock.expectNone(`${base}/api/market/articles/${FR_ID}/publish`);
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);
  });

  it('regenerate queues the rewrite and shows the marker the API returned', () => {
    loadArticles([articleFixture()]);

    component.regenerate(component.topics()[0]);
    httpMock
      .expectOne(`${base}/api/market/articles/${EN_ID}/regenerate`)
      .flush({ ...articleFixture(), regeneratingAt: '2026-12-19T10:00:00Z' });

    expect(component.isRegenerating(component.articles()[0])).toBe(true);
    expect(component.inFlight()).toBe(1);
    expect(component.message()).toContain('Regenerating');
  });

  it('regenerate names every language it queued', () => {
    loadArticles([
      articleFixture({ topicKey: 'BZ.F:2026-12-17', language: 'en' }),
      articleFixture({ id: 'b', topicKey: 'BZ.F:2026-12-17', language: 'fr' }),
    ]);

    component.regenerate(component.topics()[0]);
    httpMock.expectOne(`${base}/api/market/articles/${EN_ID}/regenerate`).flush(articleFixture());
    httpMock.expectOne(`${base}/api/market/articles/${FR_ID}/regenerate`).flush(articleFixture());

    expect(component.message()).toBe('Regenerating EN + FR of BZ.F:2026-12-17 — one full LLM pass each.');
  });

  it('polls while a rewrite is in flight and stops once it lands', () => {
    vi.useFakeTimers();
    try {
      loadArticles([articleFixture({ regeneratingAt: '2026-12-19T10:00:00Z' })]);
      expect(component.inFlight()).toBe(1);

      vi.advanceTimersByTime(4000);
      const req = httpMock.expectOne(`${base}/api/market/articles`);
      expect(req.request.method).toBe('GET');
      req.flush([articleFixture({ regeneratingAt: null })]);

      // The marker cleared → nothing left to wait for, so no further poll is scheduled.
      expect(component.inFlight()).toBe(0);
      vi.advanceTimersByTime(20_000);
      httpMock.verify();
    } finally {
      vi.useRealTimers();
    }
  });

  it('drops the Regenerating note once the last rewrite lands', () => {
    vi.useFakeTimers();
    try {
      loadArticles([articleFixture()]);

      component.regenerate(component.topics()[0]);
      httpMock
        .expectOne(`${base}/api/market/articles/${EN_ID}/regenerate`)
        .flush({ ...articleFixture(), regeneratingAt: '2026-12-19T10:00:00Z' });
      expect(component.message()).toContain('Regenerating');
      expect(component.inFlight()).toBe(1);

      // The rewrite lands: the poll comes back with the marker cleared, and the stale note —
      // which would otherwise keep claiming a pass is running — must disappear with it.
      vi.advanceTimersByTime(4000);
      httpMock
        .expectOne(`${base}/api/market/articles`)
        .flush([articleFixture({ regeneratingAt: null })]);

      expect(component.inFlight()).toBe(0);
      expect(component.message()).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('regenerate refuses a second click on a row already being rewritten', () => {
    loadArticles([articleFixture({ regeneratingAt: '2026-12-19T10:00:00Z' })]);

    component.regenerate(component.topics()[0]);

    httpMock.expectNone(`${base}/api/market/articles/${EN_ID}/regenerate`);
  });

  it('regenerate reports a refusal from the API', () => {
    loadArticles([articleFixture()]);

    component.regenerate(component.topics()[0]);
    httpMock
      .expectOne(`${base}/api/market/articles/${EN_ID}/regenerate`)
      .flush({ title: 'Already being regenerated.' }, { status: 400, statusText: 'Bad Request' });

    expect(component.message()).toBeTruthy();
    expect(component.inFlight()).toBe(0);

    // The failure reloads the queue; answering with nothing keeps it from asking for closes.
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);
  });
});
