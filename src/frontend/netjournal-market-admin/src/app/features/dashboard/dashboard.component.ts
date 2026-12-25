import { Component, OnInit, inject, signal, ChangeDetectionStrategy } from '@angular/core';
import { DatePipe, UpperCasePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import {
  MarketApiService,
  MarketArticle,
  MarketInstrument,
  MarketProvider,
  MarketRun,
} from '../../core/market-api.service';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import { runDuration, runErrorCount, runStatusClass } from '../../core/market-format';

// Landing view: how collection is doing and what is waiting on a human. The "awaiting review"
// tile is the only one allowed to carry warning colour — everything else is neutral, so the
// one thing that needs an operator is the one thing that stands out.
//
// MarketArticle carries no drafted-at timestamp (only publishedAt, which is null while a draft
// is open), so the queue panel names the model rather than a date it does not have.
@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [DatePipe, UpperCasePipe, RouterLink],
  changeDetection: ChangeDetectionStrategy.Eager,
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1 class="page-title">Market Intelligence</h1>
          <p class="page-sub">State of collection and the review queue, at a glance.</p>
        </div>
        <div class="page-actions">
          <a class="btn" routerLink="/runs">
            <span class="material-symbols-outlined" aria-hidden="true">history</span> All runs
          </a>
          <a class="btn" routerLink="/articles">
            <span class="material-symbols-outlined" aria-hidden="true">rate_review</span> Review
            queue
          </a>
        </div>
      </div>

      <div class="kpis">
        <div class="kpi" style="--i: 0">
          <span class="kpi-label">Providers</span>
          <span class="kpi-value num">{{ animated()[0] }}</span>
          <span class="kpi-note"
            >{{ enabledCount() }} enabled · {{ providers().length - enabledCount() }} disabled</span
          >
        </div>
        <div class="kpi" style="--i: 1">
          <span class="kpi-label">Instruments</span>
          <span class="kpi-value num">{{ animated()[1] }}</span>
          <span class="kpi-note">{{ coolingCount() }} in cooldown</span>
        </div>
        <div class="kpi" style="--i: 2">
          <span class="kpi-label">Quotes written, last run</span>
          <span class="kpi-value num">{{ animated()[2] }}</span>
          <span class="kpi-note">of {{ lastRun()?.instrumentsTotal ?? 0 }} attempted</span>
        </div>
        <div class="kpi kpi-alert" style="--i: 3">
          <span class="kpi-label">Awaiting review</span>
          <span class="kpi-value num">{{ animated()[3] }}</span>
          <span class="kpi-note">drafts open, nothing publishes automatically</span>
        </div>
      </div>

      <div class="grid-2">
        <section class="panel">
          <div class="panel-head">
            <span class="material-symbols-outlined" aria-hidden="true">history</span>
            Last collection run
          </div>
          <div class="panel-pad">
            @if (lastRun(); as run) {
              <dl class="facts">
                <dt>Started</dt>
                <dd class="num">{{ run.startedAt | date: 'yyyy-MM-dd HH:mm' }}</dd>
                <dt>Duration</dt>
                <dd class="num">{{ duration(run) }}</dd>
                <dt>Status</dt>
                <dd>
                  <span class="badge" [class]="statusClass(run.status)">{{ run.status }}</span>
                </dd>
                <dt>Quotes written</dt>
                <dd class="num">{{ run.quotesWritten }} of {{ run.instrumentsTotal }}</dd>
                <dt>Errors</dt>
                <dd class="num">{{ errorCount(run) }}</dd>
              </dl>
            } @else {
              <div class="empty">
                <span class="material-symbols-outlined" aria-hidden="true">history</span>
                <span class="empty-title">No run has completed yet</span>
                <span class="empty-hint">
                  Start one from the Collect now button in the header, or wait for the scheduled
                  run.
                </span>
              </div>
            }
          </div>
        </section>

        <section class="panel">
          <div class="panel-head">
            <span class="material-symbols-outlined" aria-hidden="true">rate_review</span>
            Needs a decision
          </div>
          @if (drafts().length) {
            <table class="data">
              <thead>
                <tr>
                  <th>Symbol</th>
                  <th>Title</th>
                  <th>Lang</th>
                  <th>Model</th>
                </tr>
              </thead>
              <tbody>
                @for (a of drafts(); track a.id; let i = $index) {
                  <tr style="--i: {{ i }}">
                    <td class="symbol">{{ symbolOf(a.topicKey) }}</td>
                    <td>{{ a.title }}</td>
                    <td class="mono muted">{{ a.language | uppercase }}</td>
                    <td class="mono muted">{{ a.model }}</td>
                  </tr>
                }
              </tbody>
            </table>
          } @else {
            <div class="empty">
              <span class="material-symbols-outlined" aria-hidden="true">task_alt</span>
              <span class="empty-title">Nothing waiting on you</span>
              <span class="empty-hint">Every drafted article has been published or rejected.</span>
            </div>
          }
        </section>
      </div>
    </div>
  `,
})
export class DashboardComponent implements OnInit {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);

  providers = signal<MarketProvider[]>([]);
  instruments = signal<MarketInstrument[]>([]);
  runs = signal<MarketRun[]>([]);
  drafts = signal<MarketArticle[]>([]);

  providerCount = signal(0);
  instrumentCount = signal(0);
  runCount = signal(0);
  /** Sum of quotes written across every run — there is no global quote-count endpoint. */
  quoteCount = signal(0);

  /** The four KPI figures as displayed, ticking up once their data has landed. */
  animated = signal([0, 0, 0, 0]);

  /** How many of the four loads have returned; the tick runs on the fourth. */
  private loaded = 0;

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => this.load());
  }

  ngOnInit() {
    this.load();
  }

  load() {
    this.api.getProviders().subscribe((p) => {
      this.providers.set(p);
      this.providerCount.set(p.length);
      this.settled();
    });
    this.api.getInstruments().subscribe((i) => {
      this.instruments.set(i);
      this.instrumentCount.set(i.length);
      this.settled();
    });
    this.api.getRuns().subscribe((r) => {
      this.runs.set(r);
      this.runCount.set(r.length);
      this.quoteCount.set(r.reduce((sum, run) => sum + run.quotesWritten, 0));
      this.settled();
    });
    this.api.getArticles().subscribe((a) => {
      this.drafts.set(a.filter((x) => x.status === 'draft').slice(0, 6));
      this.settled();
    });
  }

  private settled() {
    if (++this.loaded < 4) return;
    this.countUp([
      this.providerCount(),
      this.instrumentCount(),
      this.lastRun()?.quotesWritten ?? 0,
      this.drafts().length,
    ]);
  }

  // Counters tick up once, from a visible resting value, so a slow load still ends somewhere
  // readable. Reduced motion gets the final numbers immediately.
  private countUp(targets: number[]) {
    if (!this.motionAllowed()) {
      this.animated.set(targets);
      return;
    }
    const start = performance.now();
    const step = (now: number) => {
      const t = Math.min((now - start) / 520, 1);
      const eased = 1 - Math.pow(1 - t, 3);
      this.animated.set(targets.map((v) => Math.round(v * eased)));
      if (t < 1) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  }

  private motionAllowed(): boolean {
    // matchMedia is absent outside a browser, so a test environment must not throw on it.
    try {
      return !window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    } catch {
      return false;
    }
  }

  enabledCount(): number {
    return this.providers().filter((p) => p.enabled).length;
  }

  coolingCount(): number {
    return this.instruments().filter((i) => i.nextAttemptAt !== null).length;
  }

  /** Most recent run, whatever order the API returned them in. */
  lastRun(): MarketRun | undefined {
    return [...this.runs()].sort((a, b) => b.startedAt.localeCompare(a.startedAt))[0];
  }

  symbolOf(topicKey: string): string {
    return topicKey.split(':')[0];
  }

  // Shared with the runs table; bound as fields so the template can call them.
  errorCount = runErrorCount;
  duration = runDuration;
  statusClass = runStatusClass;
}
