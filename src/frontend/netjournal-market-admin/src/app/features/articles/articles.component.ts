import {
  Component,
  OnDestroy,
  OnInit,
  computed,
  inject,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { DatePipe, UpperCasePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MatDialog } from '@angular/material/dialog';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import { MarketApiService, MarketArticle } from '../../core/market-api.service';
import { articleStatusClass } from '../../core/market-format';
import { ArticleEditDialogComponent } from './article-edit-dialog.component';

// Review queue. One row per topic and language — the nested topic → language tab groups this
// replaces buried a draft three levels down. GET /articles takes no filter, so all three
// filters are client-side.
@Component({
  selector: 'app-articles',
  standalone: true,
  imports: [DatePipe, UpperCasePipe, FormsModule],
  template: `
    <div class="page">
      <div class="page-head">
        <div>
          <h1 class="page-title">Review queue</h1>
          <p class="page-sub">
            LLM-drafted articles, one row per topic and language. Nothing publishes without a
            decision here.
          </p>
        </div>
        <div class="page-actions">
          <span class="count">
            <b>{{ drafts().length }}</b> drafts open
            @if (inFlight() > 0) {
              · <b>{{ inFlight() }}</b> being rewritten
            }
          </span>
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

          <div class="seg" role="group" aria-label="Language">
            @for (option of languageOptions; track option.value) {
              <button
                type="button"
                [attr.aria-pressed]="languageFilter() === option.value"
                (click)="languageFilter.set(option.value)"
              >
                {{ option.label }}
              </button>
            }
          </div>

          <label class="field field-search">
            <span class="material-symbols-outlined" aria-hidden="true">search</span>
            <input
              type="search"
              placeholder="Title or symbol"
              aria-label="Title or symbol"
              [ngModel]="search()"
              (ngModelChange)="search.set($event)"
            />
          </label>

          <span class="toolbar-spacer"></span>
          <span class="count"
            ><b>{{ filtered().length }}</b> of {{ articles().length }}</span
          >
        </div>

        @if (message()) {
          <p class="note" role="status">{{ message() }}</p>
        }

        @if (filtered().length) {
          <table class="data">
            <thead>
              <tr>
                <th>Status</th>
                <th>Symbol</th>
                <th>Title</th>
                <th>Lang</th>
                <th>Model</th>
                <th>Published</th>
                <th class="right">Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (a of filtered(); track a.id; let i = $index) {
                <tr style="--i: {{ i }}">
                  <td>
                    <span class="badge" [class]="statusClass(a.status)">{{ a.status }}</span>
                    @if (isRegenerating(a)) {
                      <span class="badge busy">regenerating…</span>
                    }
                  </td>
                  <td class="symbol">{{ symbolOf(a.topicKey) }}</td>
                  <td>{{ a.title }}</td>
                  <td class="mono muted">{{ a.language | uppercase }}</td>
                  <td class="mono muted">{{ a.model }}</td>
                  <td class="num muted nowrap">
                    {{ a.publishedAt ? (a.publishedAt | date: 'yyyy-MM-dd HH:mm') : '—' }}
                  </td>
                  <td>
                    <div class="row-actions">
                      @if (a.status === 'draft') {
                        <button
                          type="button"
                          class="icon-btn"
                          [disabled]="isRegenerating(a)"
                          title="Edit {{ a.title }}"
                          (click)="openEdit(a)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">edit</span>
                        </button>
                        <button
                          type="button"
                          class="icon-btn"
                          [class.busy]="isRegenerating(a)"
                          [disabled]="isRegenerating(a)"
                          title="Regenerate from fresh data"
                          (click)="regenerate(a)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">
                            {{ isRegenerating(a) ? 'progress_activity' : 'autorenew' }}
                          </span>
                        </button>
                        <button
                          type="button"
                          class="icon-btn ok"
                          [disabled]="isRegenerating(a)"
                          title="Publish {{ a.title }}"
                          (click)="publish(a)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">check</span>
                        </button>
                        <button
                          type="button"
                          class="icon-btn no"
                          [disabled]="isRegenerating(a)"
                          title="Reject {{ a.title }}"
                          (click)="reject(a)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">close</span>
                        </button>
                      } @else {
                        <span class="dim">—</span>
                      }
                    </div>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        } @else {
          <div class="empty">
            <span class="material-symbols-outlined" aria-hidden="true">rate_review</span>
            <span class="empty-title">Nothing in this view</span>
            <span class="empty-hint">
              Clear a filter, or wait for the next article run to draft something.
            </span>
          </div>
        }
      </section>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [
    `
      .note {
        margin: 0;
        padding: var(--space-sm) var(--space-md);
        font-size: var(--text-sm);
        color: var(--color-muted);
        background: var(--color-surface-raised);
        border-bottom: 1px solid var(--color-border);
      }
      .icon-btn.busy {
        color: var(--color-primary);
      }
      .icon-btn.busy .material-symbols-outlined {
        animation: nj-spin 1.2s linear infinite;
      }
      .icon-btn:disabled {
        opacity: 0.45;
        cursor: not-allowed;
      }
      .badge.busy {
        margin-inline-start: var(--space-xs);
        color: var(--color-primary);
      }
      @keyframes nj-spin {
        to {
          transform: rotate(360deg);
        }
      }
    `,
  ],
})
export class ArticlesComponent implements OnInit, OnDestroy {
  private api = inject(MarketApiService);
  private realtime = inject(MarketRealtimeService);
  private dialog = inject(MatDialog);

  articles = signal<MarketArticle[]>([]);
  statusFilter = signal<'' | 'draft' | 'published' | 'rejected'>('');
  languageFilter = signal<'' | 'fr' | 'en'>('');
  search = signal('');

  message = signal<string | null>(null);

  /** How many rows the API reports as being rewritten right now. */
  inFlight = computed(() => this.articles().filter((a) => a.regeneratingAt !== null).length);

  readonly statusOptions = [
    { value: '' as const, label: 'All' },
    { value: 'draft' as const, label: 'Drafts' },
    { value: 'published' as const, label: 'Published' },
    { value: 'rejected' as const, label: 'Rejected' },
  ];

  readonly languageOptions = [
    { value: '' as const, label: 'All' },
    { value: 'fr' as const, label: 'FR' },
    { value: 'en' as const, label: 'EN' },
  ];

  statusClass = articleStatusClass;

  private poll: ReturnType<typeof setTimeout> | null = null;

  // effect() needs an injection context; a constructor is one, ngOnInit is not.
  constructor() {
    this.realtime.onMarketChange(() => this.load());
  }

  ngOnInit() {
    this.load();
  }

  ngOnDestroy() {
    this.stopPolling();
  }

  load() {
    this.api.getArticles().subscribe({
      next: (articles) => {
        this.articles.set(articles);
        this.schedulePolling();
      },
      error: (error) => console.error('Failed to load articles:', error),
    });
  }

  /**
   * The in-flight marker lives on the row, so the wait survives a reload and every open tab
   * sees it. Polling stops itself the moment the last rewrite lands.
   *
   * shortcut: the hub push already reloads this list, so this is a fallback for the case where
   * the broker is down and no push arrives. Drop it only if a stale list is acceptable then.
   */
  private schedulePolling() {
    this.stopPolling();
    if (this.inFlight() === 0) return;
    this.poll = setTimeout(() => this.load(), 4000);
  }

  private stopPolling() {
    if (this.poll !== null) {
      clearTimeout(this.poll);
      this.poll = null;
    }
  }

  isRegenerating(article: MarketArticle): boolean {
    return article.regeneratingAt !== null;
  }

  drafts(): MarketArticle[] {
    return this.articles().filter((a) => a.status === 'draft');
  }

  filtered(): MarketArticle[] {
    const q = this.search().trim().toLowerCase();
    const status = this.statusFilter();
    const language = this.languageFilter();

    return this.articles().filter(
      (a) =>
        (!q || a.title.toLowerCase().includes(q) || a.topicKey.toLowerCase().includes(q)) &&
        (!status || a.status === status) &&
        (!language || a.language === language),
    );
  }

  symbolOf(topicKey: string): string {
    return topicKey.split(':')[0];
  }

  // Edit opens the review dialog (markdown source + rendered preview). A save closes it with
  // `true` and the list reloads.
  openEdit(article: MarketArticle) {
    const ref = this.dialog.open(ArticleEditDialogComponent, {
      data: article,
      width: '900px',
      maxWidth: '95vw',
    });
    ref.afterClosed().subscribe((saved) => {
      if (saved) this.load();
    });
  }

  publish(article: MarketArticle) {
    this.api.publishArticle(article.id).subscribe({
      next: () => this.load(),
      error: (error) => console.error('Failed to publish article:', error),
    });
  }

  reject(article: MarketArticle) {
    this.api.rejectArticle(article.id).subscribe({
      next: () => this.load(),
      error: (error) => console.error('Failed to reject article:', error),
    });
  }

  /**
   * Queue a rewrite against data read now. The API answers immediately; the row then carries
   * its own in-flight marker and the poller below watches for it to clear.
   */
  regenerate(article: MarketArticle) {
    if (this.isRegenerating(article)) return;

    this.message.set(null);

    this.api.regenerateArticle(article.id).subscribe({
      next: (rewritten) => {
        // Show the marker at once rather than waiting for the next poll.
        this.articles.update((articles) =>
          articles.map((a) => (a.id === rewritten.id ? rewritten : a)),
        );
        this.schedulePolling();
        this.message.set(`Regenerating “${article.title}” — this is one full LLM pass.`);
      },
      error: (error) => {
        this.message.set(error?.message ?? 'Could not queue the regeneration.');
        console.error('Failed to queue article regeneration:', error);
      },
    });
  }
}
