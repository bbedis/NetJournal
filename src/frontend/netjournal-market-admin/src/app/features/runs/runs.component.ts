import { Component, OnInit, inject, signal, ChangeDetectionStrategy } from '@angular/core';
import { DatePipe } from '@angular/common';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import { MarketApiService, MarketRun } from '../../core/market-api.service';
import { runDuration, runErrorCount, runStatusClass } from '../../core/market-format';

// Every collect cycle. The errors column is a count, not the raw JSONB: the array is unreadable
// at cell width, and the count is what tells you whether to look.
@Component({
  selector: 'app-runs',
  standalone: true,
  imports: [DatePipe],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1 class="page-title">Collection runs</h1>
          <p class="page-sub">
            Every collect cycle: what it attempted, what it wrote, and how much of it failed.
          </p>
        </div>
      </div>

      <section class="panel">
        <div class="toolbar">
          <div class="seg" role="group" aria-label="Status">
            @for (option of statusOptions; track option.value) {
              <button
                type="button"
                [attr.aria-pressed]="statusFilter() === option.value"
                (click)="statusFilter.set(option.value)"
              >
                {{ option.label }}
              </button>
            }
          </div>

          <span class="toolbar-spacer"></span>
          <span class="count"
            ><b>{{ filtered().length }}</b> of {{ runs().length }}</span
          >
        </div>

        @if (filtered().length) {
          <table class="data">
            <thead>
              <tr>
                <th>Started</th>
                <th>Finished</th>
                <th>Status</th>
                <th>Mode</th>
                <th class="right">Instruments</th>
                <th class="right">Quotes</th>
                <th class="right">Duration</th>
                <th class="right">Errors</th>
              </tr>
            </thead>
            <tbody>
              @for (r of filtered(); track r.id; let i = $index) {
                <tr style="--i: {{ i }}">
                  <td class="num nowrap">{{ r.startedAt | date: 'yyyy-MM-dd HH:mm' }}</td>
                  <td class="num muted nowrap">
                    {{ r.finishedAt ? (r.finishedAt | date: 'yyyy-MM-dd HH:mm') : '—' }}
                  </td>
                  <td>
                    <span class="badge" [class]="statusClass(r.status)">{{ r.status }}</span>
                  </td>
                  <td class="mono muted">{{ r.runMode }}</td>
                  <td class="right num">{{ r.instrumentsTotal }}</td>
                  <td class="right num" [class.pos]="r.quotesWritten >= r.instrumentsTotal">
                    {{ r.quotesWritten }}
                  </td>
                  <td class="right num muted">{{ duration(r) }}</td>
                  <td class="right">
                    @if (errorCount(r)) {
                      <span class="badge badge-warning">{{ errorCount(r) }}</span>
                    } @else {
                      <span class="zero">0</span>
                    }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        } @else {
          <div class="empty">
            <span class="material-symbols-outlined" aria-hidden="true">history</span>
            <span class="empty-title">No run to show</span>
            <span class="empty-hint">
              Start one from the Collect now button in the header, or clear the status filter.
            </span>
          </div>
        }
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [],
})
export class RunsComponent implements OnInit {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);

  runs = signal<MarketRun[]>([]);
  statusFilter = signal<'' | 'succeeded' | 'partial' | 'failed'>('');

  readonly statusOptions = [
    { value: '' as const, label: 'All' },
    { value: 'succeeded' as const, label: 'Succeeded' },
    { value: 'partial' as const, label: 'Partial' },
    { value: 'failed' as const, label: 'Failed' },
  ];

  // Shared with the dashboard's last-run panel.
  errorCount = runErrorCount;
  duration = runDuration;
  statusClass = runStatusClass;

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => this.load());
  }

  ngOnInit() {
    this.load();
  }

  load() {
    this.api.getRuns().subscribe({
      next: (runs) => this.runs.set(runs),
      error: (error) => console.error('Failed to load runs:', error),
    });
  }

  /** Newest first, whatever order the API returned. */
  filtered(): MarketRun[] {
    const status = this.statusFilter();
    return this.runs()
      .filter((r) => !status || r.status === status)
      .sort((a, b) => b.startedAt.localeCompare(a.startedAt));
  }
}
