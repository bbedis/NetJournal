import {
  Component,
  OnInit,
  computed,
  inject,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import {
  MarketApiService,
  MarketInstrument,
  InstrumentRequest,
} from '../../core/market-api.service';

// The curated universe. Six filters stack here because the API lists instruments without any
// filter parameters, and 27 rows is small enough to narrow in the browser.
//
// kindFilter / continentFilter / countryFilter stay plain fields and applyFilters() stays a
// method: the spec assigns and calls them directly.
@Component({
  selector: 'app-instruments',
  standalone: true,
  imports: [DatePipe, FormsModule, RouterLink],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1 class="page-title">Instruments</h1>
          <p class="page-sub">
            The curated universe: what we collect, from where, and how often. State follows the
            cooldown the collector writes after a failed chain.
          </p>
        </div>
        <div class="page-actions">
          <a class="btn" routerLink="/quotes">
            <span class="material-symbols-outlined" aria-hidden="true">monitoring</span> Quotes
          </a>
          <button type="button" class="btn" (click)="toggleAdding()">
            <span class="material-symbols-outlined" aria-hidden="true">
              {{ adding() ? 'close' : 'add' }}
            </span>
            {{ adding() ? 'Cancel' : 'Add instrument' }}
          </button>
        </div>
      </div>

      @if (adding()) {
        <section class="panel">
          <div class="panel-head">
            <span class="material-symbols-outlined" aria-hidden="true">add</span>
            New instrument
          </div>
          <div class="panel-pad">
            <div class="form-grid">
              <label class="field">
                <span class="field-label">Symbol</span>
                <input
                  type="text"
                  aria-label="Symbol"
                  [ngModel]="draft().symbol"
                  (ngModelChange)="patch({ symbol: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Name</span>
                <input
                  type="text"
                  aria-label="Name"
                  [ngModel]="draft().name"
                  (ngModelChange)="patch({ name: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Kind</span>
                <select
                  aria-label="Kind"
                  [ngModel]="draft().kind"
                  (ngModelChange)="patch({ kind: $event })"
                >
                  @for (k of kindChoices; track k) {
                    <option [value]="k">{{ k }}</option>
                  }
                </select>
              </label>
              <label class="field">
                <span class="field-label">Provider</span>
                <select
                  aria-label="Provider"
                  [ngModel]="draft().providerId"
                  (ngModelChange)="patch({ providerId: $event })"
                >
                  @for (p of providers(); track p.id) {
                    <option [value]="p.id">{{ p.name }}</option>
                  }
                </select>
              </label>
              <label class="field">
                <span class="field-label">Continent</span>
                <input
                  type="text"
                  aria-label="Continent"
                  [ngModel]="draft().continent"
                  (ngModelChange)="patch({ continent: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Country (2 letters)</span>
                <input
                  type="text"
                  maxlength="2"
                  aria-label="Country"
                  [ngModel]="draft().country"
                  (ngModelChange)="patch({ country: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Currency</span>
                <input
                  type="text"
                  aria-label="Currency"
                  [ngModel]="draft().currency"
                  (ngModelChange)="patch({ currency: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Fetch frequency</span>
                <select
                  aria-label="Fetch frequency"
                  [ngModel]="draft().fetchFrequency"
                  (ngModelChange)="patch({ fetchFrequency: $event })"
                >
                  @for (f of frequencyChoices; track f) {
                    <option [value]="f">{{ f }}</option>
                  }
                </select>
              </label>
            </div>

            @if (error(); as message) {
              <p class="error" role="alert">{{ message }}</p>
            }

            <div class="form-actions">
              <button
                type="button"
                class="btn btn-primary"
                (click)="create()"
                [disabled]="!canCreate() || creating()"
              >
                {{ creating() ? 'Creating…' : 'Create instrument' }}
              </button>
            </div>
          </div>
        </section>
      }

      <section class="panel">
        <div class="toolbar">
          <label class="field field-search">
            <span class="material-symbols-outlined" aria-hidden="true">search</span>
            <input
              type="search"
              placeholder="Symbol or name"
              aria-label="Symbol or name"
              [ngModel]="search()"
              (ngModelChange)="search.set($event); applyFilters()"
            />
          </label>

          <label class="field">
            <span class="field-label">Kind</span>
            <select
              aria-label="Kind"
              [ngModel]="kindFilter"
              (ngModelChange)="kindFilter = $event; applyFilters()"
            >
              <option value="">All</option>
              @for (k of kinds(); track k) {
                <option [value]="k">{{ k }}</option>
              }
            </select>
          </label>

          <label class="field">
            <span class="field-label">Continent</span>
            <select
              aria-label="Continent"
              [ngModel]="continentFilter"
              (ngModelChange)="continentFilter = $event; applyFilters()"
            >
              <option value="">All</option>
              @for (c of continents(); track c) {
                <option [value]="c">{{ c }}</option>
              }
            </select>
          </label>

          <label class="field">
            <span class="field-label">Country</span>
            <select
              aria-label="Country"
              [ngModel]="countryFilter"
              (ngModelChange)="countryFilter = $event; applyFilters()"
            >
              <option value="">All</option>
              @for (c of countries(); track c) {
                <option [value]="c">{{ c }}</option>
              }
            </select>
          </label>

          <label class="field">
            <span class="field-label">Provider</span>
            <select
              aria-label="Provider"
              [ngModel]="providerFilter()"
              (ngModelChange)="providerFilter.set($event); applyFilters()"
            >
              <option value="">All</option>
              @for (p of providers(); track p.id) {
                <option [value]="p.id">{{ p.name }}</option>
              }
            </select>
          </label>

          <div class="seg" role="group" aria-label="State">
            @for (option of stateOptions; track option.value) {
              <button
                type="button"
                [attr.aria-pressed]="stateFilter() === option.value"
                (click)="stateFilter.set(option.value); applyFilters()"
              >
                {{ option.label }}
              </button>
            }
          </div>

          <span class="toolbar-spacer"></span>
          <span class="count"
            ><b>{{ filtered().length }}</b> of {{ instruments().length }}</span
          >
        </div>

        @if (error(); as message) {
          <p class="error banner" role="alert">{{ message }}</p>
        }

        @if (filtered().length) {
          <table class="data">
            <thead>
              <tr>
                <th>Symbol</th>
                <th>Name</th>
                <th>Kind</th>
                <th>Geo</th>
                <th>Ccy</th>
                <th>Provider</th>
                <th>Freq</th>
                <th>Last fetched</th>
                <th class="right">State</th>
                <th class="right">Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (i of filtered(); track i.id; let idx = $index) {
                <tr style="--i: {{ idx }}">
                  <td class="symbol">{{ i.symbol }}</td>
                  <td>{{ i.name }}</td>
                  <td>
                    <span class="badge badge-neutral">{{ i.kind }}</span>
                  </td>
                  <td class="muted">{{ i.continent }}{{ i.country ? ' · ' + i.country : '' }}</td>
                  <td class="mono muted">{{ i.currency ?? '—' }}</td>
                  <td class="mono muted">{{ providerName(i.providerId) }}</td>
                  <td class="muted">{{ i.fetchFrequency }}</td>
                  <td class="num muted nowrap">
                    {{ i.lastFetchedAt ? (i.lastFetchedAt | date: 'yyyy-MM-dd HH:mm') : '—' }}
                  </td>
                  <td class="right nowrap">
                    <span class="badge" [class]="stateClass(i)">{{ stateOf(i) }}</span>
                    @if (i.nextAttemptAt) {
                      <span class="dim num">until {{ i.nextAttemptAt | date: 'HH:mm' }}</span>
                    }
                  </td>
                  <td>
                    <div class="row-actions">
                      <button
                        type="button"
                        class="icon-btn"
                        title="Toggle {{ i.symbol }}"
                        (click)="toggleEnabled(i, !i.enabled)"
                      >
                        <span class="material-symbols-outlined" aria-hidden="true">
                          {{ i.enabled ? 'toggle_on' : 'toggle_off' }}
                        </span>
                      </button>
                      <button
                        type="button"
                        class="icon-btn"
                        title="Test fetch {{ i.symbol }}"
                        (click)="testFetch(i)"
                      >
                        <span class="material-symbols-outlined" aria-hidden="true">bolt</span>
                      </button>
                      @if (testResults()[i.id]) {
                        <span
                          class="mono"
                          [class]="testResults()[i.id] === 'FAILED' ? 'neg' : 'pos'"
                        >
                          {{ testResults()[i.id] }}
                        </span>
                      }

                      @if (confirming() === i.id) {
                        <button
                          type="button"
                          class="icon-btn no"
                          title="Confirm: delete {{ i.symbol }}"
                          (click)="remove(i)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true"
                            >delete_forever</span
                          >
                        </button>
                        <button
                          type="button"
                          class="icon-btn"
                          title="Keep {{ i.symbol }}"
                          (click)="confirming.set(null)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">close</span>
                        </button>
                      } @else {
                        <button
                          type="button"
                          class="icon-btn no"
                          title="Delete {{ i.symbol }}"
                          (click)="confirming.set(i.id)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">delete</span>
                        </button>
                      }
                    </div>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        } @else {
          <div class="empty">
            <span class="material-symbols-outlined" aria-hidden="true">search_off</span>
            <span class="empty-title">No instrument matches</span>
            <span class="empty-hint">
              Six filters are stacked here; clear one, or reset them all.
            </span>
          </div>
        }
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [
    `
      .form-grid {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
        gap: var(--space-md);
      }

      .form-actions {
        margin-top: var(--space-md);
      }
      .error {
        color: var(--color-danger);
        font-size: var(--text-sm);
        margin: var(--space-sm) 0 0;
      }

      /* The delete refusal lands above the table, not inside a cell. */
      .error.banner {
        margin: 0;
        padding: var(--space-sm) var(--space-md);
        border-bottom: 1px solid var(--color-border);
      }
    `,
  ],
})
export class InstrumentsComponent implements OnInit {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);

  instruments = signal<MarketInstrument[]>([]);
  filtered = signal<MarketInstrument[]>([]);
  testResults = signal<Record<string, string>>({});

  // Provider names for the table; the instrument only carries the id.
  providers = signal<{ id: string; name: string }[]>([]);
  search = signal('');
  providerFilter = signal('');
  stateFilter = signal<'' | 'ready' | 'cooling' | 'disabled'>('');

  kindFilter = '';
  continentFilter = '';
  countryFilter = '';

  // ---- add / delete ---------------------------------------------------------
  adding = signal(false);
  creating = signal(false);
  error = signal<string | null>(null);
  draft = signal<NewInstrument>(emptyDraft());

  /** The row whose delete is armed; a second click on the same row is what deletes. */
  confirming = signal<string | null>(null);

  readonly kindChoices = ['stock', 'index', 'commodity'];
  readonly frequencyChoices = ['daily', 'weekly'];

  /** Symbol, name and provider are required; the rest may be null. */
  canCreate = computed(() => {
    const d = this.draft();
    return d.symbol.trim() !== '' && d.name.trim() !== '' && d.providerId !== '';
  });

  patch(fields: Partial<NewInstrument>) {
    this.draft.update((d) => ({ ...d, ...fields }));
  }

  /** One banner serves the form and the table, so opening or closing clears it. */
  toggleAdding() {
    this.error.set(null);
    this.adding.update((value) => !value);
  }

  remove(instrument: MarketInstrument) {
    this.error.set(null);
    this.api.deleteInstrument(instrument.id).subscribe({
      next: () => {
        this.confirming.set(null);
        this.load();
      },
      // Collected history blocks the delete; the message says so and points at disabling.
      error: (error) => this.error.set(error?.message ?? 'Could not delete the instrument.'),
    });
  }

  create() {
    if (this.creating() || !this.canCreate()) return;
    this.creating.set(true);
    this.error.set(null);

    const d = this.draft();
    this.api
      .createInstrument({
        symbol: d.symbol.trim().toUpperCase(),
        name: d.name.trim(),
        kind: d.kind,
        continent: d.continent.trim() || null,
        country: d.country.trim().toUpperCase() || null,
        currency: d.currency.trim() || null,
        providerId: d.providerId,
        fetchFrequency: d.fetchFrequency,
        enabled: true,
      })
      .subscribe({
        next: () => {
          this.creating.set(false);
          this.adding.set(false);
          this.draft.set(emptyDraft());
          this.load();
        },
        error: (error) => {
          this.creating.set(false);
          this.error.set(error?.message ?? 'Could not create the instrument.');
        },
      });
  }

  readonly stateOptions = [
    { value: '' as const, label: 'All' },
    { value: 'ready' as const, label: 'Ready' },
    { value: 'cooling' as const, label: 'Cooling' },
    { value: 'disabled' as const, label: 'Disabled' },
  ];

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => this.load());
  }

  ngOnInit() {
    this.load();
  }

  load() {
    // Names are only needed to render the Provider column; a failed lookup leaves it blank
    // rather than blocking the instrument list.
    this.api.getProviders().subscribe({
      next: (providers) => this.providers.set(providers.map((p) => ({ id: p.id, name: p.name }))),
      error: (error) => console.error('Failed to load provider names:', error),
    });

    this.api.getInstruments().subscribe({
      next: (instruments) => {
        this.instruments.set(instruments);
        this.applyFilters();
      },
      error: (error) => console.error('Failed to load instruments:', error),
    });
  }

  providerName(id: string) {
    return this.providers().find((p) => p.id === id)?.name ?? '—';
  }

  kinds(): string[] {
    return [...new Set(this.instruments().map((i) => i.kind))].sort();
  }

  continents(): string[] {
    return [
      ...new Set(
        this.instruments()
          .map((i) => i.continent)
          .filter((c): c is string => c !== null),
      ),
    ].sort();
  }

  countries(): string[] {
    return [
      ...new Set(
        this.instruments()
          .map((i) => i.country)
          .filter((c): c is string => c !== null),
      ),
    ].sort();
  }

  // ready = enabled and not waiting out a cooldown; cooling = a next attempt is scheduled.
  stateOf(instrument: MarketInstrument): 'ready' | 'cooling' | 'disabled' {
    if (!instrument.enabled) return 'disabled';
    return instrument.nextAttemptAt ? 'cooling' : 'ready';
  }

  stateClass(instrument: MarketInstrument) {
    const state = this.stateOf(instrument);
    return state === 'ready'
      ? 'badge-success'
      : state === 'cooling'
        ? 'badge-warning'
        : 'badge-neutral';
  }

  applyFilters() {
    const q = this.search().trim().toLowerCase();
    const provider = this.providerFilter();
    const state = this.stateFilter();

    this.filtered.set(
      this.instruments().filter(
        (i) =>
          (!q || i.symbol.toLowerCase().includes(q) || i.name.toLowerCase().includes(q)) &&
          (!this.kindFilter || i.kind === this.kindFilter) &&
          (!this.continentFilter || i.continent === this.continentFilter) &&
          (!this.countryFilter || i.country === this.countryFilter) &&
          (!provider || i.providerId === provider) &&
          (!state || this.stateOf(i) === state),
      ),
    );
  }

  toggleEnabled(instrument: MarketInstrument, enabled: boolean) {
    const request: InstrumentRequest = {
      symbol: instrument.symbol,
      name: instrument.name,
      kind: instrument.kind,
      continent: instrument.continent,
      country: instrument.country,
      currency: instrument.currency,
      providerId: instrument.providerId,
      fetchFrequency: instrument.fetchFrequency,
      enabled,
    };
    this.api.updateInstrument(instrument.id, request).subscribe({
      next: (updated) => {
        this.instruments.update((list) => list.map((i) => (i.id === updated.id ? updated : i)));
        this.applyFilters();
      },
      error: (error) => console.error('Failed to update instrument:', error),
    });
  }

  testFetch(instrument: MarketInstrument) {
    this.api.testInstrument(instrument.id).subscribe({
      next: (quote) => {
        this.testResults.update((r) => ({
          ...r,
          [instrument.id]: `${quote.close} (${quote.provider})`,
        }));
      },
      error: (error) => {
        this.testResults.update((r) => ({ ...r, [instrument.id]: 'FAILED' }));
        console.error('Test fetch failed:', error);
      },
    });
  }
}

interface NewInstrument {
  symbol: string;
  name: string;
  kind: string;
  continent: string;
  country: string;
  currency: string;
  providerId: string;
  fetchFrequency: string;
}

const emptyDraft = (): NewInstrument => ({
  symbol: '',
  name: '',
  kind: 'stock',
  continent: '',
  country: '',
  currency: '',
  providerId: '',
  fetchFrequency: 'daily',
});
