import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { vi } from 'vitest';
import { RealtimeService } from '@core/realtime.service';
import { SearchStateService } from '@core/search-state.service';
import { NewArticlesBannerComponent } from './new-articles-banner.component';

describe('NewArticlesBannerComponent', () => {
  let fixture: ComponentFixture<NewArticlesBannerComponent>;
  let realtime: RealtimeService;
  let state: SearchStateService;
  // vi.fn, not jasmine.createSpy: this runner exposes vitest globals, not the jasmine API.
  const routerMock = { navigate: vi.fn(), url: '/search' };

  beforeEach(async () => {
    TestBed.resetTestingModule();
    vi.clearAllMocks();
    routerMock.url = '/search';
    await TestBed.configureTestingModule({
      imports: [NewArticlesBannerComponent],
      providers: [{ provide: Router, useValue: routerMock }],
    }).compileComponents();

    fixture = TestBed.createComponent(NewArticlesBannerComponent);
    realtime = TestBed.inject(RealtimeService);
    state = TestBed.inject(SearchStateService);
    fixture.detectChanges();
  });

  const banner = (): HTMLElement | null =>
    fixture.nativeElement.querySelector('.banner');

  // The count lives in its own span: textContent of the whole banner concatenates the
  // buttons without spaces, so the plural check has to read the span alone.
  const countText = (): string | null =>
    fixture.nativeElement.querySelector('.banner span')?.textContent ?? null;

  it('stays hidden while no batch is pending', () => {
    expect(banner()).toBeNull();
  });

  it('shows the accumulated count once a batch lands', () => {
    realtime.onArticlesNew({ batchId: 'b1', count: 11 });
    fixture.detectChanges();
    expect(countText()).toBe('11 new articles');
  });

  it('uses the singular for one article', () => {
    realtime.onArticlesNew({ batchId: 'b1', count: 1 });
    fixture.detectChanges();
    expect(countText()).toBe('1 new article');
  });

  it('"Go home" while already on /search re-runs the query in place and acknowledges', () => {
    spyOn(state, 'requestRefresh');
    realtime.onArticlesNew({ batchId: 'b1', count: 11 });
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('.go') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(state.requestRefresh).toHaveBeenCalledTimes(1);
    expect(routerMock.navigate).not.toHaveBeenCalled();
    expect(realtime.newArticles()).toBe(0);
    expect(banner()).toBeNull();
  });

  it('"Go home" from elsewhere navigates to the search page', () => {
    spyOn(state, 'requestRefresh');
    routerMock.url = '/article/abc';
    realtime.onArticlesNew({ batchId: 'b1', count: 5 });
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('.go') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(routerMock.navigate).toHaveBeenCalledWith(['/search']);
    expect(state.requestRefresh).not.toHaveBeenCalled();
    expect(realtime.newArticles()).toBe(0);
  });

  it('keeps the count flipping on its plates while the notice is up', () => {
    realtime.onArticlesNew({ batchId: 'b1', count: 5 });
    fixture.detectChanges();

    const plate = fixture.nativeElement.querySelector('.flap b');
    // The ambient loop is the whole point of the notice: computed, not just declared.
    // Angular prefixes scoped keyframe names (_ngcontent-…_), so match the suffix.
    expect(getComputedStyle(plate).animationName).toContain('nj-flap');
    expect(getComputedStyle(plate).animationIterationCount).toBe('infinite');
    // Spaces are bare gaps: no plate, no flip.
    const space = fixture.nativeElement.querySelector('.flap b.sp');
    expect(getComputedStyle(space).animationName).toBe('none');
  });

  it('dismiss clears the pending count without navigating', () => {
    realtime.onArticlesNew({ batchId: 'b1', count: 5 });
    fixture.detectChanges();

    (fixture.nativeElement.querySelector('.dismiss') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(realtime.newArticles()).toBe(0);
    expect(routerMock.navigate).not.toHaveBeenCalled();
    expect(banner()).toBeNull();
  });
});