import {
  Component,
  OnInit,
  computed,
  inject,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import { MarketApiService, MarketProvider, ProviderRequest } from '../../core/market-api.service';

// Provider registry. Read to scan, written in place: the quota windows and the enabled flag
// are the admin-editable fields (the auth column names an environment variable, never a key),
// so they stay editable in the row and the base URL stays read-only display.
//
// Filtering is client-side on purpose: GET /api/market/providers takes no filter parameters,
// and the registry is a dozen rows.
@Component({
  selector: 'app-providers',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1 class="page-title">Providers</h1>
          <p class="page-sub">
            The sources we may call, and the quota windows verified against them. The auth column
            names the environment variable, never a key.
          </p>
        </div>
        <div class="page-actions">
          <button type="button" class="btn" (click)="toggleAdding()">
            <span class="material-symbols-outlined" aria-hidden="true">
              {{ adding() ? 'close' : 'add' }}
            </span>
            {{ adding() ? 'Cancel' : 'Add provider' }}
          </button>
        </div>
      </div>

      @if (adding()) {
        <section class="panel">
          <div class="panel-head">
            <span class="material-symbols-outlined" aria-hidden="true">add</span>
            New provider
          </div>
          <div class="panel-pad">
            <div class="form-grid">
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
                <span class="field-label">Base URL</span>
                <input
                  type="text"
                  aria-label="Base URL"
                  [ngModel]="draft().baseUrl"
                  (ngModelChange)="patch({ baseUrl: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Auth header (env var name)</span>
                <input
                  type="text"
                  aria-label="Auth header"
                  [ngModel]="draft().authHeader"
                  (ngModelChange)="patch({ authHeader: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Calls / min</span>
                <input
                  type="number"
                  aria-label="Calls per minute"
                  [ngModel]="draft().ratePerMin"
                  (ngModelChange)="patch({ ratePerMin: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Calls / day</span>
                <input
                  type="number"
                  aria-label="Calls per day"
                  [ngModel]="draft().ratePerDay"
                  (ngModelChange)="patch({ ratePerDay: $event })"
                />
              </label>
              <label class="field">
                <span class="field-label">Calls / month</span>
                <input
                  type="number"
                  aria-label="Calls per month"
                  [ngModel]="draft().ratePerMonth"
                  (ngModelChange)="patch({ ratePerMonth: $event })"
                />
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
                {{ creating() ? 'Creating…' : 'Create provider' }}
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
              placeholder="Name or base URL"
              aria-label="Search providers"
              [ngModel]="search()"
              (ngModelChange)="search.set($event)"
            />
          </label>

          <div class="seg" role="group" aria-label="Enabled">
            @for (option of enabledOptions; track option.value) {
              <button
                type="button"
                [attr.aria-pressed]="enabledFilter() === option.value"
                (click)="enabledFilter.set(option.value)"
              >
                {{ option.label }}
              </button>
            }
          </div>

          <span class="toolbar-spacer"></span>
          <span class="count"
            ><b>{{ filtered().length }}</b> of {{ providers().length }}</span
          >
        </div>

        @if (error(); as message) {
          <p class="error banner" role="alert">{{ message }}</p>
        }

        @if (filtered().length) {
          <table class="data">
            <thead>
              <tr>
                <th>Name</th>
                <th>Base URL</th>
                <th>Auth header</th>
                <th class="right">/min</th>
                <th class="right">/day</th>
                <th class="right">/month</th>
                <th class="right">Enabled</th>
                <th class="right">Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (p of filtered(); track p.id; let i = $index) {
                <tr style="--i: {{ i }}">
                  <td class="strong">{{ p.name }}</td>
                  <td class="mono muted">{{ p.baseUrl }}</td>
                  <td>
                    @if (p.authHeader) {
                      <span class="badge badge-info mono">{{ p.authHeader }}</span>
                    } @else {
                      <span class="dim">—</span>
                    }
                  </td>
                  <td class="right">
                    <input
                      class="num right quota"
                      type="number"
                      [ngModel]="p.ratePerMin"
                      (ngModelChange)="p.ratePerMin = $event"
                      [attr.aria-label]="p.name + ' calls per minute'"
                    />
                  </td>
                  <td class="right">
                    <input
                      class="num right quota"
                      type="number"
                      [ngModel]="p.ratePerDay"
                      (ngModelChange)="p.ratePerDay = $event"
                      [attr.aria-label]="p.name + ' calls per day'"
                    />
                  </td>
                  <td class="right">
                    <input
                      class="num right quota"
                      type="number"
                      [ngModel]="p.ratePerMonth"
                      (ngModelChange)="p.ratePerMonth = $event"
                      [attr.aria-label]="p.name + ' calls per month'"
                    />
                  </td>
                  <td class="right">
                    <label class="switch">
                      <input
                        type="checkbox"
                        [ngModel]="p.enabled"
                        (ngModelChange)="p.enabled = $event"
                        [attr.aria-label]="p.name + ' enabled'"
                      />
                      <span class="badge" [class]="p.enabled ? 'badge-success' : 'badge-neutral'">
                        {{ p.enabled ? 'enabled' : 'disabled' }}
                      </span>
                    </label>
                  </td>
                  <td>
                    <div class="row-actions">
                      <button
                        type="button"
                        class="icon-btn ok"
                        title="Save {{ p.name }}"
                        (click)="saveProvider(p)"
                      >
                        <span class="material-symbols-outlined" aria-hidden="true">save</span>
                      </button>

                      @if (confirming() === p.id) {
                        <button
                          type="button"
                          class="icon-btn no"
                          title="Confirm: delete {{ p.name }}"
                          (click)="remove(p)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true"
                            >delete_forever</span
                          >
                        </button>
                        <button
                          type="button"
                          class="icon-btn"
                          title="Keep {{ p.name }}"
                          (click)="confirming.set(null)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">close</span>
                        </button>
                      } @else {
                        <button
                          type="button"
                          class="icon-btn no"
                          title="Delete {{ p.name }}"
                          (click)="confirming.set(p.id)"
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
            <span class="empty-title">No provider matches</span>
            <span class="empty-hint"
              >Clear the search, or switch the Enabled filter back to All.</span
            >
          </div>
        }
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [
    `
      /* The quota inputs sit inside a table cell, so they carry no field chrome of their own. */
      .quota {
        width: 5.5rem;
        padding: 2px var(--space-sm);
        border: 1px solid transparent;
        border-radius: var(--radius-sm);
        background: transparent;
        color: var(--color-foreground);
        text-align: right;
      }

      .quota:hover {
        border-color: var(--color-border-strong);
      }
      .quota:focus {
        border-color: var(--color-primary);
        background: var(--color-surface);
        outline: none;
      }

      .switch {
        display: inline-flex;
        cursor: pointer;
      }
      .switch input {
        position: absolute;
        opacity: 0;
        width: 1px;
        height: 1px;
      }
      .switch input:focus-visible + .badge {
        outline: 2px solid var(--color-primary);
        outline-offset: 2px;
      }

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
export class ProvidersComponent implements OnInit {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);

  providers = signal<MarketProvider[]>([]);
  search = signal('');
  enabledFilter = signal<'' | 'true' | 'false'>('');

  readonly enabledOptions = [
    { value: '' as const, label: 'All' },
    { value: 'true' as const, label: 'Enabled' },
    { value: 'false' as const, label: 'Disabled' },
  ];

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => this.loadProviders());
  }

  ngOnInit() {
    this.loadProviders();
  }

  filtered(): MarketProvider[] {
    const q = this.search().trim().toLowerCase();
    const enabled = this.enabledFilter();
    return this.providers().filter(
      (p) =>
        (!q || p.name.toLowerCase().includes(q) || p.baseUrl.toLowerCase().includes(q)) &&
        (enabled === '' || String(p.enabled) === enabled),
    );
  }

  loadProviders() {
    this.api.getProviders().subscribe({
      next: (providers) => this.providers.set(providers),
      error: (error) => console.error('Failed to load providers:', error),
    });
  }

  saveProvider(provider: MarketProvider) {
    this.api.updateProvider(provider.id, this.toRequest(provider)).subscribe({
      next: () => this.loadProviders(),
      error: (error) => console.error('Failed to save provider:', error),
    });
  }

  // ---- add / delete ---------------------------------------------------------
  adding = signal(false);
  creating = signal(false);
  error = signal<string | null>(null);

  /** The row whose delete is armed; a second click on the same row is what deletes. */
  confirming = signal<string | null>(null);
  draft = signal<NewProvider>({
    name: '',
    baseUrl: '',
    authHeader: '',
    ratePerMin: '',
    ratePerDay: '',
    ratePerMonth: '',
  });

  /** Name and base URL are the only fields the validator requires. */
  canCreate = computed(() => this.draft().name.trim() !== '' && this.draft().baseUrl.trim() !== '');

  patch(fields: Partial<NewProvider>) {
    this.draft.update((d) => ({ ...d, ...fields }));
  }

  /** One banner serves the form and the table, so opening or closing clears it. */
  toggleAdding() {
    this.error.set(null);
    this.adding.update((value) => !value);
  }

  create() {
    if (this.creating() || !this.canCreate()) return;
    this.creating.set(true);
    this.error.set(null);

    const d = this.draft();
    this.api
      .createProvider({
        name: d.name.trim(),
        baseUrl: d.baseUrl.trim(),
        authHeader: d.authHeader.trim() || null,
        ratePerMin: toRate(d.ratePerMin),
        ratePerDay: toRate(d.ratePerDay),
        ratePerMonth: toRate(d.ratePerMonth),
        enabled: true,
      })
      .subscribe({
        next: () => {
          this.creating.set(false);
          this.adding.set(false);
          this.draft.set({
            name: '',
            baseUrl: '',
            authHeader: '',
            ratePerMin: '',
            ratePerDay: '',
            ratePerMonth: '',
          });
          this.loadProviders();
        },
        error: (error) => {
          this.creating.set(false);
          this.error.set(error?.message ?? 'Could not create the provider.');
        },
      });
  }

  remove(provider: MarketProvider) {
    this.error.set(null);
    this.api.deleteProvider(provider.id).subscribe({
      next: () => {
        this.confirming.set(null);
        this.loadProviders();
      },
      // A provider an instrument still names is refused with the count in the message.
      error: (error) => this.error.set(error?.message ?? 'Could not delete the provider.'),
    });
  }

  /**
   * An emptied quota field must go out as null, not "". A number input hands ngModel a string,
   * and "" does not bind to the backend's int? — the validator would reject the whole request.
   */
  private toRequest(provider: MarketProvider): ProviderRequest {
    return {
      name: provider.name,
      baseUrl: provider.baseUrl,
      authHeader: provider.authHeader,
      ratePerMin: toRate(provider.ratePerMin),
      ratePerDay: toRate(provider.ratePerDay),
      ratePerMonth: toRate(provider.ratePerMonth),
      enabled: provider.enabled,
    };
  }
}

interface NewProvider {
  name: string;
  baseUrl: string;
  authHeader: string;
  ratePerMin: string;
  ratePerDay: string;
  ratePerMonth: string;
}

const toRate = (value: number | string | null): number | null => {
  const parsed = typeof value === 'number' ? value : parseInt(String(value ?? ''), 10);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : null;
};
