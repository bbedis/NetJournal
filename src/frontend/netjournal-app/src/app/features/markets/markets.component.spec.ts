import { ComponentFixture, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { provideRouter } from '@angular/router';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { of } from 'rxjs';
import { vi } from 'vitest';
import { provideCharts, withDefaultRegisterables } from 'ng2-charts';
import { MarketsComponent } from './markets.component';
import { MarketService } from '@core/market.service';
import { MarketInstrument, MarketQuote } from '@shared/models/market.model';
import { RealtimeService } from '@core/realtime.service';

// Captures the markets page's market:changed callback so tests can fire it.
let marketChange: (() => void) | null = null;
const realtimeStub = {
  newArticles: signal(0),
  onMarketChange: (cb: () => void) => {
    marketChange = cb;
    return () => {
      marketChange = null;
    };
  },
} as unknown as RealtimeService;

const instrument = (id: string, symbol: string, name: string, continent: string): MarketInstrument => ({
  id,
  symbol,
  name,
  kind: 'stock',
  continent,
  country: null,
  currency: 'USD',
  providerId: 'tiingo',
  fetchFrequency: 'daily',
  enabled: true,
  lastFetchedAt: null,
  nextAttemptAt: null,
});

const quote = (instrumentId: string, date: string, close: number): MarketQuote => ({
  id: `${instrumentId}-${date}`,
  instrumentId,
  quoteDate: date,
  open: close,
  high: close,
  low: close,
  close,
  volume: 1000,
  currency: 'USD',
  provider: 'tiingo',
  collectedAt: `${date}T00:00:00Z`,
});

const INSTRUMENTS: MarketInstrument[] = [
  instrument('i1', 'AAPL', 'Apple Inc.', 'North America'),
  instrument('i2', 'MSFT', 'Microsoft Corp.', 'North America'),
  instrument('i3', 'MC.PA', 'LVMH', 'Europe'),
];

const QUOTES: Record<string, MarketQuote[]> = {
  i1: [quote('i1', '2026-06-01', 100), quote('i1', '2026-06-02', 105)],
  i2: [quote('i2', '2026-06-01', 200), quote('i2', '2026-06-02', 190)],
  i3: [quote('i3', '2026-06-01', 50), quote('i3', '2026-06-02', 51)],
};

describe('MarketsComponent', () => {
  let component: MarketsComponent;
  let fixture: ComponentFixture<MarketsComponent>;
  let market: MarketService;
  let quotesCallCount = 0;

  beforeEach(async () => {
    // The stub is module-level: clear its captured callback and count between tests.
    marketChange = null;
    realtimeStub.newArticles.set(0);
    await TestBed.configureTestingModule({
      imports: [MarketsComponent],
      // Mirrors app.config.ts: without the chart.js registration a selected row mounts a
      // canvas whose scales were never registered.
      providers: [
        provideRouter([]),
        provideHttpClientTesting(),
        provideCharts(withDefaultRegisterables()),
        MarketService,
        // The realtime leg is stubbed: the page reloads and toasts only on market:changed,
        // and the toast stacks above the articles banner using newArticles().
        { provide: RealtimeService, useValue: realtimeStub },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(MarketsComponent);
    component = fixture.componentInstance;
    market = TestBed.inject(MarketService);
    quotesCallCount = 0;
    vi.spyOn(market, 'getInstruments').mockReturnValue(of(INSTRUMENTS));
    vi.spyOn(market, 'getQuotes').mockImplementation((id: string) => {
      quotesCallCount++;
      return of(QUOTES[id] ?? []);
    });
    fixture.detectChanges();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('groups instruments by continent, known continents first', () => {
    expect(component.groups().map((g) => g.continent)).toEqual(['North America', 'Europe']);
  });

  it('renders one row per instrument', () => {
    const rows = fixture.nativeElement.querySelectorAll('tbody tr');
    expect(rows.length).toBe(3);
  });

  it('colours the day move by direction', () => {
    const rows = fixture.nativeElement.querySelectorAll('tbody tr');
    // AAPL 100 -> 105 is up; MSFT 200 -> 190 is down.
    expect(rows[0].querySelector('.up')).toBeTruthy();
    expect(rows[1].querySelector('.down')).toBeTruthy();
  });

  it('rounds a float32-quantised price for display without touching the stored value', () => {
    expect(component.formatPrice(78.88999938964844)).toBe('78.89');
    expect(component.formatPrice(50539.15)).toBe('50,539.15');
    expect(component.formatPrice(null)).toBe('—');
  });

  it('formats the change and per-cent with a sign', () => {
    expect(component.formatChange(5)).toBe('+5.00');
    expect(component.formatChange(-5)).toBe('-5.00');
    expect(component.formatChange(null)).toBe('—');
    expect(component.formatPct(5)).toBe('+5.00%');
    expect(component.formatPct(null)).toBe('—');
  });

  it('reloads quotes for every instrument when the range changes', () => {
    const before = quotesCallCount;
    component.setRange('5Y');
    expect(component.range()).toBe('5Y');
    expect(quotesCallCount).toBe(before + INSTRUMENTS.length);
  });

  it('ignores a range change to the range already active', () => {
    const before = quotesCallCount;
    component.setRange('1Y');
    expect(quotesCallCount).toBe(before);
  });

  it('toggles an instrument into and out of the comparison chart', () => {
    expect(component.chartData().datasets.length).toBe(0);
    component.toggleSelect('i1');
    expect(component.selected().has('i1')).toBe(true);
    expect(component.chartData().datasets.length).toBe(1);
    component.toggleSelect('i1');
    expect(component.selected().has('i1')).toBe(false);
    expect(component.chartData().datasets.length).toBe(0);
  });

  it('offers a clear button once something is selected, and empties the chart with it', () => {
    const clearButton = (): HTMLButtonElement | null =>
      fixture.nativeElement.querySelector('.panel-head button');

    fixture.detectChanges();
    expect(clearButton()).toBeNull();

    component.toggleSelect('i1');
    component.toggleSelect('i3');
    fixture.detectChanges();
    expect(clearButton()).toBeTruthy();
    expect(component.chartData().datasets.length).toBe(2);

    clearButton()?.click();
    fixture.detectChanges();

    expect(component.selected().size).toBe(0);
    expect(component.chartData().datasets.length).toBe(0);
    expect(clearButton()).toBeNull();
  });

  it('labels each comparison dataset with the instrument symbol', () => {
    component.toggleSelect('i3');
    const datasets = component.chartData().datasets;
    expect(datasets.length).toBe(1);
    expect(datasets[0].label).toBe('MC.PA');
  });

  it('shows the market toast on market:changed and hides it only on dismiss', () => {
    marketChange?.();
    fixture.detectChanges();

    const toast = fixture.nativeElement.querySelector('.toast') as HTMLElement;
    expect(toast).not.toBeNull();
    expect(toast.textContent).toContain('Market data updated');

    (fixture.nativeElement.querySelector('.toast .dismiss') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.toast')).toBeNull();
  });

  it('stacks the toast above the articles banner while a batch is pending', () => {
    marketChange?.();
    fixture.detectChanges();
    const toast = fixture.nativeElement.querySelector('.toast') as HTMLElement;
    expect(toast.style.bottom).toBe('var(--space-lg)');

    realtimeStub.newArticles.set(9);
    fixture.detectChanges();
    expect(toast.style.bottom).toContain('calc');

    realtimeStub.newArticles.set(0);
    fixture.detectChanges();
    expect(toast.style.bottom).toBe('var(--space-lg)');
  });
});