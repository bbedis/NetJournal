import {
  ChangeDetectionStrategy,
  Component,
  OnDestroy,
  OnInit,
  computed,
  inject,
  signal,
} from '@angular/core';
import { catchError, finalize, forkJoin, map, of, switchMap, Subscription } from 'rxjs';
import { ChartData, ChartOptions } from 'chart.js';
import { BaseChartDirective } from 'ng2-charts';
import { MarketService } from '@core/market.service';
import { RealtimeService } from '@core/realtime.service';
import { ArticleSubject, MarketArticle, MarketInstrument, MarketQuote } from '@shared/models/market.model';
import { HeaderComponent } from '@shared/components/header/header.component';
import { RouterLink } from '@angular/router';
import {
  excerpt,
  fetchWindow,
  groupByContinent,
  performers,
  rebasePct,
  RANGES,
  rangeWindow,
  sortRows,
  sparkAreaPoints,
  sparklinePoints,
  toRows,
  withinRange,
  MarketRange,
  SortColumn,
} from './market-metrics';

const SPARK_WIDTH = 120;
const SPARK_HEIGHT = 28;
/** How many articles the brick shows before the reader opens one. */
const ARTICLES_SHOWN = 5;
/**
 * A subject only earns a slot if it moved at least this much, in per-cent, on the session the
 * note is about. Absolute, so a fall counts. The bar lives with the query, not here: the API
 * applies it before the rows are chosen, so a quiet day shortens the rail instead of filling it
 * with notes that were never newsworthy.
 */
const MIN_MOVE_PCT = 2;

/** One colour per comparison, assigned in the order they were picked — as Bloomberg's chips are. */
const SERIES_COLORS = [
  '#2563eb',
  '#f97316',
  '#16a34a',
  '#dc2626',
  '#7c3aed',
  '#0891b2',
  '#ca8a04',
  '#be185d',
];

@Component({
  selector: 'app-markets',
  imports: [HeaderComponent, BaseChartDirective, RouterLink],
  templateUrl: './markets.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host {
      display: block;
      min-height: 100vh;
      background: var(--color-background);
    }

    .markets {
      display: flex;
      flex-direction: column;
      gap: var(--space-xl);
      padding: var(--space-lg);
      max-width: 1400px;
      margin: 0 auto;
    }

    /* Light toast: fixed, top-centre, never blocks the board. */
    /* Same family as the articles banner: visible ground + halo, bottom-right. The inline
       [style.bottom] lifts it above the banner when both notices are pending (stacked). */
    .toast {
      position: fixed;
      right: var(--space-lg);
      bottom: var(--space-lg);
      display: flex;
      align-items: center;
      gap: var(--space-sm);
      padding: var(--space-sm) var(--space-md);
      background: var(--color-secondary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-full);
      box-shadow: 0 0 0 3px var(--color-focus-ring), var(--shadow-xl);
      font-size: 0.875rem;
      z-index: 30;
      opacity: 1;
      transform: translateY(0);
      transition: opacity 400ms ease, transform 400ms ease;

      @starting-style {
        opacity: 0;
        transform: translateY(100%);
      }
    }

    .toast .dismiss {
      background: none;
      border: none;
      color: var(--color-muted);
      cursor: pointer;
      font: inherit;
      line-height: 1;
      padding: 0 2px;
    }

    /* Split-flap adoption: the text rides an airport departure-board wave — every letter
       flips on its plate, staggered by --i, looping while the notice is up. Spaces are
       bare gaps, no plate and no flip. */
    .flap {
      display: inline-flex;
      gap: 3px;
      perspective: 400px;
      /* the reference board is monospaced; uniform glyphs keep the fixed plates even */
      font-family: ui-monospace, "SF Mono", Menlo, Consolas, monospace;
      font-weight: 600;
      letter-spacing: 0;
    }

    .flap b {
      font-weight: inherit;
      display: grid;
      place-items: center;
      width: 1.5em;
      height: 1.9em;
      background: linear-gradient(
        color-mix(in srgb, currentColor 16%, transparent) 0 49%,
        color-mix(in srgb, currentColor 8%, transparent) 51% 100%);
      border-radius: 4px;
      transform-origin: center;
      animation: nj-flap 3.2s ease-in-out infinite;
      animation-delay: calc(var(--i) * 0.12s);
    }

    .flap b.sp {
      background: none;
      width: 0.45em;
      animation: none;
    }

    @keyframes nj-flap {
      0%,
      55%,
      100% {
        transform: rotateX(0);
      }
      62% {
        transform: rotateX(-88deg);
      }
      69% {
        transform: rotateX(0);
      }
      74% {
        transform: rotateX(-25deg);
      }
      79% {
        transform: rotateX(0);
      }
    }

    /* Board and rail side by side; the rail collapses under the board on a narrow screen. */
    .board {
      display: grid;
      grid-template-columns: minmax(0, 1fr) 320px;
      gap: var(--space-xl);
      align-items: start;
    }

    .board-main {
      display: flex;
      flex-direction: column;
      gap: var(--space-xl);
      min-width: 0;
    }

    @media (max-width: 1000px) {
      .board {
        grid-template-columns: minmax(0, 1fr);
      }

      .articles-panel {
        position: static;
      }
    }

    /* Range switch lives in the header's projected slot. */
    .range-switch {
      display: inline-flex;
      gap: var(--space-xs);
    }

    .range-btn {
      background: none;
      border: 1px solid var(--color-border);
      color: var(--color-muted);
      padding: 4px 12px;
      border-radius: var(--shape-corner-full);
      cursor: pointer;
      font: inherit;
      font-size: 0.8125rem;
      transition: border-color var(--motion-duration-short) var(--motion-standard-decelerate),
        color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .range-btn.is-active {
      border-color: var(--color-accent);
      color: var(--color-accent);
    }

    .performers {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: var(--space-lg);
    }

    .articles-panel {
      display: grid;
      gap: var(--space-md);
      align-content: start;
      position: sticky;
      top: var(--space-lg);
    }

    /* Named apart from .panel-head on purpose: that class belongs to the chart panel. */
    .articles-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-md);
    }

    .articles-head h2 {
      margin: 0;
      font-size: 0.875rem;
      font-weight: 600;
    }

    .lang-switch {
      display: flex;
      gap: var(--space-xs);
    }

    /* A vertical list, not a row of cards: headline, preview, hairline between. */
    .article-list {
      display: grid;
      margin: 0;
      padding: 0;
      list-style: none;
    }

    .article-list li + li {
      border-top: 1px solid var(--color-divider);
    }

    .article-card {
      display: grid;
      gap: 6px;
      padding: var(--space-md) 0;
      color: inherit;
      text-decoration: none;
    }

    .article-card .date {
      display: flex;
      align-items: baseline;
      gap: var(--space-sm);
      font-size: 0.75rem;
      color: var(--color-muted);
    }

    /* The move is why the row is here: a rail that silently dropped quiet days would read as
       missing data. The .up/.down colours are the board's, not a third pair of our own. */
    .article-card .move {
      margin-left: auto;
      font-weight: 700;
    }

    .article-card .title {
      font-size: 0.9375rem;
      font-weight: 700;
      line-height: 1.3;
    }

    .article-card:hover .title {
      color: var(--color-accent);
      text-decoration: underline;
    }

    .article-card .excerpt {
      font-size: 0.8125rem;
      line-height: 1.5;
      color: var(--color-muted);
    }

    .performer-col h3 {
      margin: 0 0 var(--space-sm);
      font-size: 0.875rem;
      font-weight: 600;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--color-muted);
    }

    .performer {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-md);
      width: 100%;
      padding: var(--space-sm) var(--space-md);
      margin-bottom: var(--space-xs);
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-medium);
      color: inherit;
      font: inherit;
      cursor: pointer;
      text-align: left;
    }

    .compare-search {
      width: 100%;
      padding: var(--space-sm) var(--space-md);
      margin-bottom: var(--space-md);
      background: var(--color-background);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-medium);
      color: inherit;
      font: inherit;
    }

    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-xs);
      margin: 0 0 var(--space-md);
      padding: 0;
      list-style: none;
    }

    .chip {
      display: inline-flex;
      align-items: center;
      gap: var(--space-xs);
      padding: 2px 6px 2px 8px;
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-full);
      font-size: 0.8125rem;
    }

    .swatch {
      width: 10px;
      height: 10px;
      border-radius: 2px;
    }

    .chip-x {
      background: none;
      border: none;
      color: var(--color-muted);
      cursor: pointer;
      font: inherit;
      line-height: 1;
      padding: 0 2px;
    }

    .sort-btn {
      background: none;
      border: none;
      color: inherit;
      cursor: pointer;
      font: inherit;
      letter-spacing: inherit;
      padding: 0;
      text-transform: inherit;
    }

    .caret {
      font-size: 0.625rem;
      margin-left: 4px;
    }

    .state {
      display: flex;
      align-items: center;
      justify-content: center;
      min-height: 240px;
      color: var(--color-muted);
    }

    .state.error {
      color: var(--color-destructive);
    }

    .chart-panel {
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-large);
      padding: var(--space-lg);
    }

    .panel-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: var(--space-md);
      margin-bottom: var(--space-md);
    }

    .panel-head h2 {
      margin: 0;
      font-size: 1rem;
      font-weight: 600;
    }

    .chart-wrap {
      position: relative;
      height: 360px;
    }

    .hint {
      color: var(--color-muted);
      margin: 0;
    }

    .group h3 {
      margin: 0 0 var(--space-sm);
      font-size: 0.875rem;
      font-weight: 600;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--color-muted);
    }

    .table {
      width: 100%;
      border-collapse: collapse;
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-large);
      overflow: hidden;
    }

    .table th,
    .table td {
      padding: var(--space-sm) var(--space-md);
      text-align: left;
      border-bottom: 1px solid var(--color-border);
    }

    .table th {
      font-size: 0.75rem;
      font-weight: 600;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--color-muted);
    }

    .table tbody tr {
      cursor: pointer;
      transition: background var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .table tbody tr:hover {
      background: var(--color-secondary);
    }

    .table tbody tr.is-selected {
      background: var(--color-secondary);
    }

    .table tbody tr:last-child td {
      border-bottom: none;
    }

    .num {
      text-align: right;
      font-variant-numeric: tabular-nums;
    }

    .symbol {
      font-weight: 600;
    }

    .up {
      color: var(--color-success, #22c55e);
    }

    .down {
      color: var(--color-destructive);
    }

    .spark svg {
      display: block;
    }

    .spark polygon {
      stroke: none;
      fill: var(--color-accent);
      fill-opacity: 0.16;
    }

    .spark polyline {
      fill: none;
      stroke: var(--color-accent);
      stroke-width: 1.5;
    }

    /* Bloomberg tints the trend by the session's direction, not by the series colour. */
    .spark.up polygon {
      fill: var(--color-success, #22c55e);
    }

    .spark.up polyline {
      stroke: var(--color-success, #22c55e);
    }

    .spark.down polygon {
      fill: var(--color-destructive);
    }

    .spark.down polyline {
      stroke: var(--color-destructive);
    }

    @media (max-width: 768px) {
      .markets {
        padding: var(--space-md);
      }
    }
  `],
})
export class MarketsComponent implements OnInit, OnDestroy {
  private readonly market = inject(MarketService);
  private readonly realtime = inject(RealtimeService);
  private subscription: Subscription | null = null;

  /** "Market data updated" notice; stays until dismissed (no auto-hide). */
  readonly marketToast = signal(false);
  /** Lifts the toast above the articles banner when a batch is pending, so the two stack. */
  readonly toastBottom = computed(() =>
    this.realtime.newArticles() > 0 ? 'calc(var(--space-lg) + 3.5rem)' : 'var(--space-lg)',
  );

  /** The sentence as flip plates: one entry per character, spaces marked for the gap. */
  readonly toastLetters = computed(() => {
    const text = 'Market data updated';
    return [...text].map((ch, i) => ({ ch, i, sp: ch === ' ' }));
  });

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => {
      // Silent refresh: the board and the AI-article brick reload through their existing
      // load paths, and a light toast says the data moved. No notification elsewhere.
      this.load();
      this.loadArticles();
      this.marketToast.set(true);
    });
  }

  readonly ranges = RANGES;
  /** Table headers in display order; the trend column is not sortable. */
  readonly columns: readonly { key: SortColumn; label: string; numeric: boolean }[] = [
    { key: 'symbol', label: 'Symbol', numeric: false },
    { key: 'name', label: 'Name', numeric: false },
    { key: 'last', label: 'Last', numeric: true },
    { key: 'change', label: 'Change', numeric: true },
    { key: 'changePct', label: '%', numeric: true },
    { key: 'monthPct', label: '1 Month', numeric: true },
    { key: 'yearPct', label: '1 Year', numeric: true },
  ];
  readonly range = signal<MarketRange>('1Y');
  readonly instruments = signal<MarketInstrument[]>([]);
  readonly quotesByInstrument = signal<Record<string, MarketQuote[]>>({});
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly selected = signal<ReadonlySet<string>>(new Set());
  readonly search = signal('');
  readonly sortColumn = signal<SortColumn>('symbol');
  readonly sortDescending = signal(false);

  // The AI-article brick. Its own language and its own load: switching the chart range must
  // not refetch articles, and the brick is not derived from the quote board at all.
  readonly articleLanguages = ['en', 'fr'] as const;
  readonly articleLanguage = signal<'en' | 'fr'>('en');
  readonly articleSubjects = signal<ArticleSubject[]>([]);
  readonly articlesLoading = signal(false);

  readonly rows = computed(() => toRows(this.instruments(), this.quotesByInstrument()));
  /** Sorted, then searched — the search box filters by symbol or name, as Bloomberg's does. */
  readonly visibleRows = computed(() => {
    const sorted = sortRows(this.rows(), this.sortColumn(), this.sortDescending());
    const term = this.search().trim().toLowerCase();
    if (!term) return sorted;
    return sorted.filter(
      row =>
        row.instrument.symbol.toLowerCase().includes(term) ||
        row.instrument.name.toLowerCase().includes(term),
    );
  });
  readonly groups = computed(() => groupByContinent(this.visibleRows()));
  readonly movers = computed(() => performers(this.rows(), 5));
  /** Selected instruments as removable chips, in pick order, each with its series colour. */
  readonly chips = computed(() => {
    const symbols = new Map(this.instruments().map((i) => [i.id, i.symbol]));
    return [...this.selected()].map((id, index) => ({
      id,
      symbol: symbols.get(id) ?? id,
      color: SERIES_COLORS[index % SERIES_COLORS.length],
    }));
  });
  readonly chartData = computed<ChartData<'line'>>(() => this.buildChartData());

  readonly chartOptions: ChartOptions<'line'> = {
    responsive: true,
    maintainAspectRatio: false,
    interaction: { mode: 'index', intersect: false },
    scales: {
      x: { ticks: { autoSkip: true, maxTicksLimit: 12 } },
      y: { ticks: { callback: (value: string | number) => `${value}%` } },
    },
  };

  ngOnInit(): void {
    this.load();
    this.loadArticles();
  }

  /**
   * Refetches the brick for another language. Separate from `load()` on purpose: the board and
   * the articles share no data, so neither should reload when the other changes.
   */
  setArticleLanguage(language: 'en' | 'fr'): void {
    if (language === this.articleLanguage()) return;
    this.articleLanguage.set(language);
    this.loadArticles();
  }

  private loadArticles(): void {
    this.articlesLoading.set(true);
    this.market
      .getArticleSubjects(this.articleLanguage(), MIN_MOVE_PCT, ARTICLES_SHOWN)
      .pipe(
        // An empty brick must not read as a failure of the whole page.
        catchError(() => of([] as ArticleSubject[])),
        finalize(() => this.articlesLoading.set(false)),
      )
      .subscribe(subjects => this.articleSubjects.set(subjects));
  }

  ngOnDestroy(): void {
    this.subscription?.unsubscribe();
  }

  dismissMarketToast(): void {
    this.marketToast.set(false);
  }

  setRange(range: MarketRange): void {
    if (range === this.range()) return;
    this.range.set(range);
    this.load();
  }

  toggleSelect(id: string): void {
    const next = new Set(this.selected());
    if (next.has(id)) {
      next.delete(id);
    } else {
      next.add(id);
    }
    this.selected.set(next);
  }

  clearSelection(): void {
    this.selected.set(new Set());
  }

  sparkline(values: number[]): string {
    return sparklinePoints(values, SPARK_WIDTH, SPARK_HEIGHT);
  }

  sparkArea(values: number[]): string {
    return sparkAreaPoints(values, SPARK_WIDTH, SPARK_HEIGHT);
  }

  // Yahoo's feed carries float32-quantised prices (78.88999938964844 for 78.89); Tiingo and
  // EODHD do not. Round for display only — the stored value stays untouched.
  formatPrice(value: number | null): string {
    if (value === null) return '—';
    return value.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  formatChange(change: number | null): string {
    if (change === null) return '—';
    return `${change > 0 ? '+' : ''}${change.toFixed(2)}`;
  }

  formatPct(pct: number | null): string {
    if (pct === null) return '—';
    return `${pct > 0 ? '+' : ''}${pct.toFixed(2)}%`;
  }

  /** Template-facing: the threshold the rail is filtered by, for the empty-state wording. */
  readonly minMovePct = MIN_MOVE_PCT;

  /** Template-facing: plain-text preview under each rail headline. */
  previewOf(article: MarketArticle): string {
    return excerpt(article.body);
  }

  private load(): void {
    this.subscription?.unsubscribe();
    this.loading.set(true);
    this.error.set(null);
    const { from, to } = fetchWindow(this.range(), new Date());

    this.subscription = this.market.getInstruments().pipe(
      switchMap((instruments) => {
        this.instruments.set(instruments);
        const enabled = instruments.filter((i) => i.enabled);
        if (enabled.length === 0) {
          return of([] as readonly (readonly [string, MarketQuote[]])[]);
        }
        // One instrument failing must not blank the whole board.
        return forkJoin(
          enabled.map((instrument) =>
            this.market.getQuotes(instrument.id, from, to).pipe(
              map((quotes) => [instrument.id, quotes] as const),
              catchError(() => of([instrument.id, [] as MarketQuote[]] as const)),
            ),
          ),
        );
      }),
      map((entries) => Object.fromEntries(entries) as Record<string, MarketQuote[]>),
      finalize(() => this.loading.set(false)),
    ).subscribe({
      next: (quotes) => this.quotesByInstrument.set(quotes),
      error: () => this.error.set('Could not load market data.'),
    });
  }

  private buildChartData(): ChartData<'line'> {
    const selected = this.selected();
    if (selected.size === 0) return { labels: [], datasets: [] };

    const quotes = this.quotesByInstrument();
    const from = rangeWindow(this.range(), new Date()).from;
    const symbols = new Map(this.instruments().map((i) => [i.id, i.symbol]));
    const dates = new Set<string>();
    const pctById = new Map<string, Map<string, number>>();

    for (const id of selected) {
      const byDate = new Map<string, number>();
      // The fetch is a year or more wide; the chart only draws the selected range.
      for (const point of rebasePct(withinRange(quotes[id] ?? [], from))) {
        dates.add(point.date);
        byDate.set(point.date, point.pct);
      }
      pctById.set(id, byDate);
    }

    const labels = [...dates].sort();
    const datasets = [...selected].map((id, index) => {
      const byDate = pctById.get(id)!;
      const color = SERIES_COLORS[index % SERIES_COLORS.length];
      return {
        label: symbols.get(id) ?? id,
        data: labels.map((date) => (byDate.has(date) ? byDate.get(date)! : null)),
        borderColor: color,
        backgroundColor: color,
        spanGaps: true,
      };
    });
    return { labels, datasets };
  }

  onSearch(event: Event): void {
    this.search.set((event.target as HTMLInputElement).value);
  }

  ariaSort(column: SortColumn): string | null {
    if (this.sortColumn() !== column) return null;
    return this.sortDescending() ? 'descending' : 'ascending';
  }

  /** Caret for the sorted column; empty on every other column. */
  caret(column: SortColumn): string {
    return this.sortColumn() === column ? (this.sortDescending() ? '▼' : '▲') : '';
  }

  toggleSort(column: SortColumn): void {
    if (this.sortColumn() === column) {
      this.sortDescending.update((desc) => !desc);
    } else {
      this.sortColumn.set(column);
      this.sortDescending.set(column === 'symbol' || column === 'name' ? false : true);
    }
  }

  removeSelection(id: string): void {
    const next = new Set(this.selected());
    next.delete(id);
    this.selected.set(next);
  }
}