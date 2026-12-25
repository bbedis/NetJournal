import { Component, OnInit, inject, signal, ChangeDetectionStrategy } from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import { MarketApiService, MarketInstrument, MarketQuote } from '../../core/market-api.service';

// Daily closing prints, one row per instrument per day. The instrument picker drives the request
// — GET /api/market/instruments/{id}/quotes is the only quote listing there is.
//
// shortcut: table only — a chart needs a charting library nobody picked yet; add when asked.
@Component({
  selector: 'app-quotes',
  standalone: true,
  imports: [DatePipe, FormsModule],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1 class="page-title">Quotes</h1>
          <p class="page-sub">
            Daily closing prints, one row per instrument per day. The picker drives the request; the
            API has no cross-instrument quote listing.
          </p>
        </div>
      </div>

      <section class="panel">
        <div class="toolbar">
          <label class="field">
            <span class="field-label">Instrument</span>
            <select
              aria-label="Instrument"
              [ngModel]="instrumentId()"
              (ngModelChange)="instrumentId.set($event); load()"
            >
              @for (i of instruments(); track i.id) {
                <option [value]="i.id">{{ i.symbol }} — {{ i.name }}</option>
              }
            </select>
          </label>

          <label class="field">
            <span class="field-label">From</span>
            <input
              type="date"
              aria-label="From"
              [ngModel]="from"
              (ngModelChange)="from = $event; load()"
            />
          </label>

          <label class="field">
            <span class="field-label">To</span>
            <input
              type="date"
              aria-label="To"
              [ngModel]="to"
              (ngModelChange)="to = $event; load()"
            />
          </label>

          <span class="toolbar-spacer"></span>
          <span class="count"
            ><b>{{ rows().length }}</b> of {{ quotes().length }}</span
          >
        </div>

        @if (rows().length) {
          <table class="data">
            <thead>
              <tr>
                <th>Date</th>
                <th class="right">Open</th>
                <th class="right">High</th>
                <th class="right">Low</th>
                <th class="right">Close</th>
                <th class="right">Change</th>
                <th class="right">Volume</th>
                <th>Provider</th>
                <th>Collected</th>
              </tr>
            </thead>
            <tbody>
              @for (q of rows(); track q.quote.id; let i = $index) {
                <tr style="--i: {{ i }}">
                  <td class="num nowrap">{{ q.quote.quoteDate }}</td>
                  <td class="right num">{{ money(q.quote.open) }}</td>
                  <td class="right num muted">{{ money(q.quote.high) }}</td>
                  <td class="right num muted">{{ money(q.quote.low) }}</td>
                  <td class="right num strong">{{ money(q.quote.close) }}</td>
                  <td
                    class="right num"
                    [class.dim]="q.change === null"
                    [class.pos]="q.change !== null && q.change >= 0"
                    [class.neg]="q.change !== null && q.change < 0"
                  >
                    {{
                      q.change === null
                        ? '—'
                        : (q.change >= 0 ? '+' : '') + q.change.toFixed(2) + '%'
                    }}
                  </td>
                  <td class="right num muted">{{ volume(q.quote.volume) }}</td>
                  <td class="muted">{{ q.quote.provider }}</td>
                  <td class="num muted nowrap">
                    {{ q.quote.collectedAt | date: 'yyyy-MM-dd HH:mm' }}
                  </td>
                </tr>
              }
            </tbody>
          </table>
        } @else if (!instrumentId()) {
          <div class="empty">
            <span class="material-symbols-outlined" aria-hidden="true">candlestick_chart</span>
            <span class="empty-title">Pick an instrument</span>
            <span class="empty-hint"
              >Quotes are listed per instrument, not across the universe.</span
            >
          </div>
        } @else {
          <div class="empty">
            <span class="material-symbols-outlined" aria-hidden="true">event_busy</span>
            <span class="empty-title">No quotes in range</span>
            <span class="empty-hint">Widen the dates, or check the run history for a failure.</span>
          </div>
        }
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [],
})
export class QuotesComponent implements OnInit {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);

  instruments = signal<MarketInstrument[]>([]);
  quotes = signal<MarketQuote[]>([]);

  instrumentId = signal<string>('');
  from = '';
  to = '';

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => this.load());
  }

  ngOnInit() {
    this.api.getInstruments().subscribe({
      next: (instruments) => {
        this.instruments.set(instruments);
        if (instruments.length) this.instrumentId.set(instruments[0].id);
        this.load();
      },
      error: (error) => console.error('Failed to load instruments:', error),
    });
  }

  load() {
    const id = this.instrumentId();
    if (!id) {
      this.quotes.set([]);
      return;
    }
    this.api.getQuotes(id, this.from || undefined, this.to || undefined).subscribe({
      next: (quotes) => this.quotes.set(quotes),
      error: (error) => console.error('Failed to load quotes:', error),
    });
  }

  /** Newest first, with each row's move against the day before it. */
  rows(): { quote: MarketQuote; change: number | null }[] {
    const byDate = [...this.quotes()].sort((a, b) => b.quoteDate.localeCompare(a.quoteDate));
    return byDate.map((quote, index) => {
      const previous = byDate[index + 1];
      const change =
        previous && previous.close ? ((quote.close - previous.close) / previous.close) * 100 : null;
      return { quote, change };
    });
  }

  money(value: number | null): string {
    return value === null ? '—' : value.toFixed(2);
  }

  volume(value: number | null): string {
    return value === null ? '—' : value.toLocaleString('en-US');
  }
}
