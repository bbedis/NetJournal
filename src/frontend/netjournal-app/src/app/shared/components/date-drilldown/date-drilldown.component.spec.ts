import { ComponentFixture, TestBed } from '@angular/core/testing';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { DateDrilldownComponent } from './date-drilldown.component';
import { SearchStateService } from '@core/search-state.service';
import { SearchResult } from '@shared/models/article.model';

describe('DateDrilldownComponent', () => {
  let component: DateDrilldownComponent;
  let fixture: ComponentFixture<DateDrilldownComponent>;
  let state: SearchStateService;

  // Unified model: the facets always describe the last (filtered) response.
  const resultWith = (facets: Partial<SearchResult['facets']>): SearchResult => ({
    hits: [],
    total: 1,
    facets: {
      companies: [], persons: [], countries: [], cities: [], events: [], tags: [],
      ...facets,
    },
  });

  const dateTree = (): HTMLElement =>
    fixture.nativeElement.querySelector('.date-section') as HTMLElement;

  const treeitems = (scope: ParentNode = dateTree()): HTMLButtonElement[] =>
    Array.from(scope.querySelectorAll<HTMLButtonElement>('button[role="treeitem"]'));

  // Match on the visible label only — the chevron span carries the
  // "expand_more" ligature text, which would pollute a full-textContent match.
  const buttonWithText = (text: string): HTMLButtonElement =>
    treeitems().find(b => b.querySelector('.node-label')?.textContent?.trim() === text)!;

  beforeEach(async () => {
    TestBed.resetTestingModule();
    await TestBed.configureTestingModule({
      imports: [DateDrilldownComponent],
      providers: [SearchStateService],
    }).compileComponents();

    fixture = TestBed.createComponent(DateDrilldownComponent);
    component = fixture.componentInstance;
    state = TestBed.inject(SearchStateService);
  });

  afterEach(() => {
    state.reset();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  describe('rendering', () => {
    it('should hide the section when there are no results', () => {
      state.setResults(null);
      fixture.detectChanges();
      expect(dateTree()).toBeNull();
    });

    it('should render the years from facets.years (all of them when nothing selected)', () => {
      state.setResults(resultWith({ years: [2026, 2025] }));
      fixture.detectChanges();

      const labels = treeitems().map(b => b.querySelector('.node-label')?.textContent?.trim());
      expect(labels).toEqual(['2026', '2025']);
    });

    it('should not render month or day nodes until their parent level is selected', () => {
      state.setResults(resultWith({ years: [2026, 2025], months: [1, 6], days: [1, 15] }));
      fixture.detectChanges();

      // Only the two years are rendered (levels 2/3 hidden — no year selected).
      expect(treeitems()).toHaveLength(2);
      treeitems().forEach(b => expect(b.getAttribute('aria-level')).toBe('1'));
    });

    it('should show months (short labels) under the selected year only', () => {
      state.setResults(resultWith({ years: [2026], months: [1, 6] }));
      state.setYear(2026);
      fixture.detectChanges();

      const labels = treeitems().map(b => b.querySelector('.node-label')?.textContent?.trim());
      expect(labels).toEqual(['2026', 'Jan', 'Jun']);
    });

    it('should show days under the selected month only', () => {
      state.setResults(resultWith({ years: [2026], months: [6], days: [1, 15] }));
      state.setYear(2026);
      state.setMonth(6);
      fixture.detectChanges();

      const labels = treeitems().map(b => b.querySelector('.node-label')?.textContent?.trim());
      expect(labels).toEqual(['2026', 'Jun', '1', '15']);
    });

    it('should show a discreet "no articles" state when a selected year has no months', () => {
      state.setResults(resultWith({ years: [2026], months: [] }));
      state.setYear(2026);
      fixture.detectChanges();

      expect(dateTree().textContent).toContain('No articles');
    });

    it('should keep the selected year visible when the facets come back empty (untrap)', () => {
      state.setYear(2026);
      state.setResults(resultWith({ years: [], months: [], days: [] }));
      fixture.detectChanges();

      expect(buttonWithText('2026')).toBeDefined();
    });
  });

  describe('selection', () => {
    it('should call setYear on year click (expanding the branch)', () => {
      const spy = vi.spyOn(state, 'setYear');
      state.setResults(resultWith({ years: [2026, 2025], months: [1, 6] }));
      fixture.detectChanges();

      buttonWithText('2025').click();

      expect(spy).toHaveBeenCalledWith(2025);
    });

    it('should deselect (null) when clicking an already-selected year', () => {
      const spy = vi.spyOn(state, 'setYear');
      state.setResults(resultWith({ years: [2026, 2025], months: [1, 6] }));
      state.setYear(2026);
      fixture.detectChanges();

      buttonWithText('2026').click();

      expect(spy).toHaveBeenCalledWith(null);
    });

    it('should call setMonth on month click and deselect with null on re-click', () => {
      const spy = vi.spyOn(state, 'setMonth');
      state.setResults(resultWith({ years: [2026], months: [1, 6], days: [1, 15] }));
      state.setYear(2026);
      fixture.detectChanges();

      buttonWithText('Jun').click();
      expect(spy).toHaveBeenCalledWith(6);

      // The spy calls through, so state.month is 6; re-click deselects.
      fixture.detectChanges();
      buttonWithText('Jun').click();
      expect(spy).toHaveBeenLastCalledWith(null);
    });

    it('should call setDay on day click and deselect with null on re-click', () => {
      const spy = vi.spyOn(state, 'setDay');
      state.setResults(resultWith({ years: [2026], months: [6], days: [1, 15] }));
      state.setYear(2026);
      state.setMonth(6);
      fixture.detectChanges();

      buttonWithText('15').click();
      expect(spy).toHaveBeenCalledWith(15);

      // The spy calls through, so state.day is 15; re-click deselects.
      fixture.detectChanges();
      buttonWithText('15').click();
      expect(spy).toHaveBeenLastCalledWith(null);
    });

    it('should mark the selected node (aria-selected + .selected) and collapsed siblings', () => {
      state.setResults(resultWith({ years: [2026, 2025], months: [1, 6] }));
      state.setYear(2026);
      fixture.detectChanges();

      const selected = buttonWithText('2026');
      expect(selected.getAttribute('aria-selected')).toBe('true');
      expect(selected.classList).toContain('selected');

      const sibling = buttonWithText('2025');
      expect(sibling.getAttribute('aria-selected')).toBe('false');
      expect(sibling.classList).not.toContain('selected');
    });

    it('should set aria-expanded on parent nodes', () => {
      state.setResults(resultWith({ years: [2026, 2025], months: [1, 6] }));
      state.setYear(2026);
      fixture.detectChanges();

      expect(buttonWithText('2026').getAttribute('aria-expanded')).toBe('true');
      expect(buttonWithText('2025').getAttribute('aria-expanded')).toBe('false');
      expect(buttonWithText('Jan').getAttribute('aria-expanded')).toBe('false');
    });
  });

  describe('accessibility & keyboard', () => {
    it('should expose the tree role and aria-levels', () => {
      state.setResults(resultWith({ years: [2026], months: [6], days: [1, 15] }));
      state.setYear(2026);
      state.setMonth(6);
      fixture.detectChanges();

      expect(dateTree().getAttribute('role')).toBe('tree');
      const levels = treeitems().map(b => b.getAttribute('aria-level'));
      expect(levels).toEqual(['1', '2', '3', '3']);
    });

    it('should move focus with ArrowDown/ArrowUp (roving tabindex)', () => {
      state.setResults(resultWith({ years: [2026, 2025], months: [1, 6] }));
      state.setYear(2026);
      fixture.detectChanges();

      const [yearBtn, janBtn] = treeitems();
      expect(yearBtn.tabIndex).toBe(0);
      expect(janBtn.tabIndex).toBe(-1);

      yearBtn.focus();
      yearBtn.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
      expect(document.activeElement).toBe(janBtn);
    });

    it('should collapse an expanded month with ArrowLeft (setMonth(null))', () => {
      const spy = vi.spyOn(state, 'setMonth');
      state.setResults(resultWith({ years: [2026], months: [6], days: [1, 15] }));
      state.setYear(2026);
      state.setMonth(6);
      fixture.detectChanges();

      const monthBtn = buttonWithText('Jun');
      monthBtn.focus();
      monthBtn.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));

      expect(spy).toHaveBeenCalledWith(null);
    });
  });
});
