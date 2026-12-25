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
import { MarketInstrument, MarketQuote } from '@shared/models/market.model';
import { HeaderComponent } from '@shared/components/header/header.component';
import { groupByContinent, rebasePct, sparklinePoints, toRows } from './market-metrics';

export type MarketRange = 'YTD' | '1Y' | '5Y';

const SPARK_WIDTH = 120;
const SPARK_HEIGHT = 28;

@Component({
  selector: 'app-markets',
  imports: [HeaderComponent, BaseChartDirective],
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

    .chart-panel h2 {
      margin: 0 0 var(--space-md);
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

    .spark polyline {
      fill: none;
      stroke: var(--color-accent);
      stroke-width: 1.5;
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
  private subscription: Subscription | null = null;

  readonly ranges: readonly MarketRange[] = ['YTD', '1Y', '5Y'];
  readonly range = signal<MarketRange>('1Y');
  readonly instruments = signal<MarketInstrument[]>([]);
  readonly quotesByInstrument = signal<Record<string, MarketQuote[]>>({});
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly selected = signal<ReadonlySet<string>>(new Set());

  readonly rows = computed(() => toRows(this.instruments(), this.quotesByInstrument()));
  readonly groups = computed(() => groupByContinent(this.rows()));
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
  }

  ngOnDestroy(): void {
    this.subscription?.unsubscribe();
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

  sparkline(values: number[]): string {
    return sparklinePoints(values, SPARK_WIDTH, SPARK_HEIGHT);
  }

  formatChange(change: number | null): string {
    if (change === null) return '—';
    return `${change > 0 ? '+' : ''}${change.toFixed(2)}`;
  }

  formatPct(pct: number | null): string {
    if (pct === null) return '—';
    return `${pct > 0 ? '+' : ''}${pct.toFixed(2)}%`;
  }

  private load(): void {
    this.subscription?.unsubscribe();
    this.loading.set(true);
    this.error.set(null);
    const { from, to } = this.windowFor(this.range());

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
    const symbols = new Map(this.instruments().map((i) => [i.id, i.symbol]));
    const dates = new Set<string>();
    const pctById = new Map<string, Map<string, number>>();

    for (const id of selected) {
      const byDate = new Map<string, number>();
      for (const point of rebasePct(quotes[id] ?? [])) {
        dates.add(point.date);
        byDate.set(point.date, point.pct);
      }
      pctById.set(id, byDate);
    }

    const labels = [...dates].sort();
    const datasets = [...selected].map((id) => {
      const byDate = pctById.get(id)!;
      return {
        label: symbols.get(id) ?? id,
        data: labels.map((date) => (byDate.has(date) ? byDate.get(date)! : null)),
        spanGaps: true,
      };
    });
    return { labels, datasets };
  }

  private windowFor(range: MarketRange): { from: string; to: string } {
    const to = new Date();
    const from = new Date();
    if (range === 'YTD') {
      from.setMonth(0, 1);
    } else if (range === '1Y') {
      from.setFullYear(from.getFullYear() - 1);
    } else {
      from.setFullYear(from.getFullYear() - 5);
    }
    return { from: toIsoDate(from), to: toIsoDate(to) };
  }
}

function toIsoDate(date: Date): string {
  return date.toISOString().slice(0, 10);
}