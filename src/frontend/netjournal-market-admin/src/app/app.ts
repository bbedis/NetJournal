import {
  Component,
  HostListener,
  OnInit,
  OnDestroy,
  inject,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { MarketApiService, MarketRun } from './core/market-api.service';
import { MarketRealtimeService } from './core/market-realtime.service';

// The three palettes the console ships. Each is a token set in styles.css selected by
// [data-palette] on <html>; the switcher only moves that attribute and remembers it.
const PALETTES = [
  { id: 'ledger', label: 'Ledger', dot: '#0f6e5c' },
  { id: 'terminal', label: 'Terminal', dot: '#e8a33d' },
  { id: 'graphite', label: 'Graphite', dot: '#2f5d8c' },
] as const;

type PaletteId = (typeof PALETTES)[number]['id'];

const STORAGE_KEY = 'nj-market-palette';

// App shell: sticky header + routed content. The header carries the palette switcher, the
// API health dot and the collect trigger, so an operator can tell a broken console from an
// empty one and start a run without opening the browser tools.
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './app.html',
})
export class App implements OnInit, OnDestroy {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);

  /** The socket's connection state, for the header pill. */
  readonly liveConnected = this.realtime.connected;

  readonly palettes = PALETTES;

  /** null = not checked yet, true/false = last probe result. */
  apiUp = signal<boolean | null>(null);

  /** Newest run, for the header's "Last run … · status" pill. null = none yet. */
  lastRun = signal<MarketRun | null>(null);

  palette = signal<PaletteId>(this.storedPalette());

  /** Guards the trigger button while a run is in flight. */
  collecting = signal(false);

  scrolled = signal(false);

  readonly nav = [
    { path: '/dashboard', label: 'Dashboard', icon: 'space_dashboard' },
    { path: '/providers', label: 'Providers', icon: 'hub' },
    { path: '/instruments', label: 'Instruments', icon: 'candlestick_chart' },
    { path: '/quotes', label: 'Quotes', icon: 'monitoring' },
    { path: '/runs', label: 'Runs', icon: 'history' },
    { path: '/articles', label: 'Articles', icon: 'rate_review' },
  ];

  ngOnInit() {
    this.applyPalette(this.palette());
    this.realtime.connect();
    this.api.health().subscribe({
      next: () => this.apiUp.set(true),
      error: () => this.apiUp.set(false),
    });
    this.api.getRuns().subscribe({
      next: (runs) => {
        this.lastRun.set(
          runs.length ? [...runs].sort((a, b) => b.startedAt.localeCompare(a.startedAt))[0] : null,
        );
        this.refreshLastRunLabel();
      },
      // A dead backend already shows in the health pill; the run pill just stays absent.
      error: () => {
        this.lastRun.set(null);
        this.refreshLastRunLabel();
      },
    });

    // Minute resolution is all the pill shows, so a minute is all it needs to re-read.
    this.tick = setInterval(() => this.refreshLastRunLabel(), 60_000);
  }

  ngOnDestroy() {
    if (this.tick !== null) {
      clearInterval(this.tick);
      this.tick = null;
    }
  }

  /** The live pill. A dead socket is shown as one, not left looking current. */
  get liveLabel(): string {
    return this.liveConnected() ? 'Live' : 'Not live';
  }

  get healthLabel(): string {
    const up = this.apiUp();
    if (up === null) return 'Checking API…';
    return up ? 'API reachable' : 'API unreachable';
  }

  /**
   * "3h ago · partial" — the comp's second header pill.
   *
   * STORED, not derived. Neither a getter nor a `computed` over a ticking clock survives dev-mode
   * change detection: when the timer lands between Angular's check pass and its verify pass, the
   * template re-reads a different string than the one it was just checked against — NG0100. A
   * signal holding the finished label has a pure read path, so only `refreshLastRunLabel` can
   * ever move it, and that runs from a callback rather than from a template read.
   */
  readonly lastRunLabel = signal<string | null>(null);
  private tick: ReturnType<typeof setInterval> | null = null;

  private refreshLastRunLabel() {
    const run = this.lastRun();
    if (!run) {
      this.lastRunLabel.set(null);
      return;
    }

    const mins = Math.round((Date.now() - new Date(run.startedAt).getTime()) / 60000);
    const ago =
      mins < 1
        ? 'just now'
        : mins < 60
          ? `${mins}m ago`
          : mins < 60 * 24
            ? `${Math.round(mins / 60)}h ago`
            : `${Math.round(mins / (60 * 24))}d ago`;
    this.lastRunLabel.set(`${ago} · ${run.status}`);
  }

  get lastRunDot(): string {
    const run = this.lastRun();
    if (!run) return 'dot-muted';
    if (run.status === 'succeeded') return 'dot-success';
    if (run.status === 'partial') return 'dot-warning';
    if (run.status === 'failed') return 'dot-danger';
    return 'dot-muted';
  }

  setPalette(id: PaletteId) {
    this.palette.set(id);
    this.applyPalette(id);
    // Private-mode browsers throw on write; the console still works, it just forgets.
    try {
      localStorage.setItem(STORAGE_KEY, id);
    } catch {
      /* not persisted */
    }
  }

  collect() {
    if (this.collecting()) return;
    this.collecting.set(true);
    this.api.triggerCollect().subscribe({
      next: () => this.collecting.set(false),
      error: () => this.collecting.set(false),
    });
  }

  // The header only earns its elevation once content has scrolled under it.
  @HostListener('window:scroll')
  onScroll() {
    this.scrolled.set(window.scrollY > 4);
  }

  private applyPalette(id: PaletteId) {
    document.documentElement.setAttribute('data-palette', id);
  }

  private storedPalette(): PaletteId {
    try {
      const saved = localStorage.getItem(STORAGE_KEY) as PaletteId | null;
      if (saved && PALETTES.some((p) => p.id === saved)) return saved;
    } catch {
      /* no stored preference */
    }
    return 'ledger';
  }
}
