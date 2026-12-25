import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withXhr } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { MatDialog } from '@angular/material/dialog';
import { of } from 'rxjs';
import { vi, type Mock } from 'vitest';
import { ArticlesComponent } from './articles.component';
import { articleFixture } from '../../core/market-fixtures';

describe('ArticlesComponent', () => {
  let component: ArticlesComponent;
  let fixture: ComponentFixture<ArticlesComponent>;
  let httpMock: HttpTestingController;
  let dialogOpen: Mock;
  const base = 'http://localhost:5001';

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

  const loadArticles = (articles: ReturnType<typeof articleFixture>[]) => {
    fixture.detectChanges();
    httpMock.expectOne(`${base}/api/market/articles`).flush(articles);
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
    const article = component.drafts()[0];

    component.openEdit(article);

    expect(dialogOpen).toHaveBeenCalled();
    // afterClosed(true) → the list reloads
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);
    expect(component.articles()).toEqual([]);
  });

  it('publish posts the review endpoint and reloads', () => {
    loadArticles([articleFixture()]);
    const article = component.drafts()[0];

    component.publish(article);
    httpMock.expectOne(`${base}/api/market/articles/${article.id}/publish`).flush(article);
    // reload after publish
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);

    expect(component.articles()).toEqual([]);
  });

  it('reject posts the review endpoint and reloads', () => {
    loadArticles([articleFixture()]);
    const article = component.drafts()[0];

    component.reject(article);
    httpMock.expectOne(`${base}/api/market/articles/${article.id}/reject`).flush(article);
    httpMock.expectOne(`${base}/api/market/articles`).flush([]);

    expect(component.articles()).toEqual([]);
  });

  it('regenerate queues the rewrite and shows the marker the API returned', () => {
    loadArticles([articleFixture()]);
    const article = component.drafts()[0];

    component.regenerate(article);
    httpMock
      .expectOne(`${base}/api/market/articles/${article.id}/regenerate`)
      .flush({ ...article, regeneratingAt: '2026-12-19T10:00:00Z' });

    expect(component.isRegenerating(component.articles()[0])).toBe(true);
    expect(component.inFlight()).toBe(1);
    expect(component.message()).toContain('Regenerating');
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

  it('regenerate refuses a second click on a row already being rewritten', () => {
    loadArticles([articleFixture({ regeneratingAt: '2026-12-19T10:00:00Z' })]);
    const article = component.drafts()[0];

    component.regenerate(article);

    httpMock.expectNone(`${base}/api/market/articles/${article.id}/regenerate`);
  });

  it('regenerate reports a refusal from the API', () => {
    loadArticles([articleFixture()]);
    const article = component.drafts()[0];

    component.regenerate(article);
    httpMock
      .expectOne(`${base}/api/market/articles/${article.id}/regenerate`)
      .flush({ title: 'Already being regenerated.' }, { status: 400, statusText: 'Bad Request' });

    expect(component.message()).toBeTruthy();
    expect(component.inFlight()).toBe(0);
  });
});
