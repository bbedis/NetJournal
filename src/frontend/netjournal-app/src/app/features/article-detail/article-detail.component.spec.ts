import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideHttpClient, withInterceptors, withXhr } from '@angular/common/http';
import { provideHttpClientTesting, HttpTestingController } from '@angular/common/http/testing';
import { ArticleDetailComponent } from './article-detail.component';
import { ArticleService } from '../../core/article.service';
import { SearchStateService } from '../../core/search-state.service';
import { errorInterceptor } from '../../core/interceptors/error.interceptor';
import { Article } from '../../shared/models/article.model';

describe('ArticleDetailComponent', () => {
  let component: ArticleDetailComponent;
  let fixture: ComponentFixture<ArticleDetailComponent>;
  let httpMock: HttpTestingController;
  let articleService: ArticleService;
  let router: any;
  let routerNavigateSpy: jasmine.Spy;

  const fakeArticle: Article = {
    id: '00000000-0000-0000-0000-000000000042',
    title: 'Detail Article Title',
    content: 'This is the full content of the article.',
    url: 'http://example.com/article',
    sourceName: 'TechCrunch',
    sourceType: 'rss',
    publishedAt: '2026-06-01T00:00:00Z',
    collectedAt: '2026-06-01T01:00:00Z',
    status: 'indexed',
    metadata: { Companies: ['Apple'], Persons: ['John Doe'], Tags: ['tech', 'AI'] },
    createdAt: '2026-06-01T01:00:00Z',
    updatedAt: '2026-06-01T01:00:00Z',
  };

  beforeEach(async () => {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [ArticleDetailComponent],
      providers: [
        provideRouter([{ path: 'article/:id', component: ArticleDetailComponent }]),
        provideHttpClient(withXhr(), withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        ArticleService,
        SearchStateService,
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(ArticleDetailComponent);
    component = fixture.componentInstance;
    httpMock = TestBed.inject(HttpTestingController);
    articleService = TestBed.inject(ArticleService);
    router = TestBed.inject(Router);
    routerNavigateSpy = spyOn(router, 'navigate');
  });

  afterEach(() => {
    httpMock.verify();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('should load article on init with valid id', () => {
    // Simulate the GUID route used by the Search API.
    (component as any).route = {
      snapshot: { paramMap: { get: (key: string) => key === 'id' ? '00000000-0000-0000-0000-000000000042' : null } },
    } as any;

    fixture.detectChanges();

    const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/00000000-0000-0000-0000-000000000042'));
    expect(req.request.method).toBe('GET');
    req.flush(fakeArticle);

    expect(component.article()!.id).toBe('00000000-0000-0000-0000-000000000042');
    expect(component.article()!.title).toBe('Detail Article Title');
    expect(component.isLoading()).toBe(false);
  });

  it('should redirect to search when no id in route', () => {
    (component as any).route = {
      snapshot: { paramMap: { get: () => null } },
    } as any;

    fixture.detectChanges();

    expect(routerNavigateSpy).toHaveBeenCalledWith(['/search']);
  });

  it('should set loading state while fetching', () => {
    (component as any).route = {
      snapshot: { paramMap: { get: (key: string) => key === 'id' ? '00000000-0000-0000-0000-000000000099' : null } },
    } as any;

    fixture.detectChanges();

    expect(component.isLoading()).toBe(true);
    expect(component.article()).toBeNull();

    const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/00000000-0000-0000-0000-000000000099'));
    req.flush(fakeArticle);

    expect(component.isLoading()).toBe(false);
  });

  it('should redirect to search on fetch error', () => {
    (component as any).route = {
      snapshot: { paramMap: { get: (key: string) => key === 'id' ? '00000000-0000-0000-0000-000000000098' : null } },
    } as any;

    fixture.detectChanges();

    const req = httpMock.expectOne(r => r.url.endsWith('/api/articles/00000000-0000-0000-0000-000000000098'));
    req.flush({ error: 'Not found' }, { status: 404, statusText: 'Not Found' });

    expect(routerNavigateSpy).toHaveBeenCalledWith(['/search']);
  });

  it('should have goBack method', () => {
    component.goBack();
    expect(routerNavigateSpy).toHaveBeenCalledWith(['/search']);
  });

  it('should keep plain-text content as text', () => {
    component.article.set(fakeArticle);
    fixture.detectChanges();
    expect(component.isRichText()).toBe(false);
    expect(fixture.nativeElement.querySelector('.article-rich')).toBeNull();
  });

  it('should render markup content as HTML', () => {
    component.article.set({ ...fakeArticle, content: '<p>Hello <strong>world</strong></p>' });
    fixture.detectChanges();

    expect(component.isRichText()).toBe(true);
    const rich = fixture.nativeElement.querySelector('.article-rich') as HTMLElement;
    expect(rich).toBeTruthy();
    expect(rich.querySelector('strong')!.textContent).toBe('world');
  });
});

import { Router } from '@angular/router';
