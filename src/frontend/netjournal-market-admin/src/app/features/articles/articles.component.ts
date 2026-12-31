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
import { forkJoin, type Observable } from 'rxjs';
import { MarketRealtimeService } from '../../core/market-realtime.service';
import { MarketApiService, MarketArticle, MarketQuote } from '../../core/market-api.service';
import { articleStatusClass, sessionMovePct } from '../../core/market-format';
import { ArticleEditDialogComponent } from './article-edit-dialog.component';

/** One topic's notes, both languages on the same line. */
interface TopicRow {
  topicKey: string;
  symbol: string;
  sessionDate: string;
  /** The language rows that exist for this topic, in `languageColumns` order. */
  byLanguage: Record<string, MarketArticle | undefined>;
  /** The move that made this topic worth a note. Null when it cannot be computed. */
  movePct: number | null;
  /** Any language row of this topic is being rewritten. */
  busy: boolean;
}

/** A topic key is "SYMBOL:YYYY-MM-DD" — the same split the API's RegenerateArticleCommandHandler makes. */
const symbolOf = (topicKey: string) => topicKey.split(':')[0];
const sessionDateOf = (topicKey: string) => topicKey.split(':').slice(1).join(':');

/** `iso` shifted by `days`, as an ISO day. The quote window is anchored on the session date. */
const shiftDays = (iso: string, days: number) => {
  const date = new Date(`${iso}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
};

/** How far back the quote window reaches before the earliest session a topic is about. */
const QUOTE_WINDOW_DAYS = 14;

// Review queue. One row per TOPIC — the EN and FR notes of a subject are read against each
// other, so splitting them across two rows made a translation drift invisible. GET /articles
// takes no filter, so all three filters are client-side.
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
            LLM-drafted articles, one row per topic with every language on it. Nothing publishes
            without a decision here.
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
            ><b>{{ topics().length }}</b> of {{ topicCount() }} topics</span
          >
        </div>

        @if (message()) {
          <p class="note" role="status">{{ message() }}</p>
        }

        @if (topics().length) {
          <table class="data">
            <thead>
              <tr>
                <th>Status</th>
                <th>Symbol</th>
                <th>Session</th>
                <th>Move</th>
                @for (lang of languageColumns(); track lang) {
                  <th>{{ lang | uppercase }}</th>
                }
                <th class="right">Actions</th>
              </tr>
            </thead>
            <tbody>
              @for (row of topics(); track row.topicKey; let i = $index) {
                <tr style="--i: {{ i }}">
                  <td>
                    @for (lang of languageColumns(); track lang) {
                      @if (row.byLanguage[lang]; as a) {
                        <span class="badge" [class]="statusClass(a.status)">
                          {{ lang | uppercase }} · {{ a.status }}
                        </span>
                      }
                    }
                    @if (row.busy) {
                      <span class="badge busy">regenerating…</span>
                    }
                  </td>
                  <td class="symbol">{{ row.symbol }}</td>
                  <td class="mono muted nowrap">{{ row.sessionDate }}</td>
                  <td class="num nowrap" [class.up]="(row.movePct ?? 0) > 0" [class.down]="(row.movePct ?? 0) < 0">
                    {{ moveLabel(row) }}
                  </td>
                  @for (lang of languageColumns(); track lang) {
                    <td>
                      @if (row.byLanguage[lang]; as a) {
                        <div class="lang-title">{{ a.title }}</div>
                        <div class="lang-meta mono muted">
                          {{ a.model }} ·
                          {{ a.publishedAt ? (a.publishedAt | date: 'yyyy-MM-dd HH:mm') : 'unpublished' }}
                        </div>
                      } @else {
                        <span class="dim">—</span>
                      }
                    </td>
                  }
                  <td>
                    <div class="row-actions">
                      @if (draftsOf(row).length) {
                        <span class="lang-tag mono">{{ draftLangs(row) }}</span>
                        <button
                          type="button"
                          class="icon-btn"
                          [disabled]="row.busy"
                          title="Edit the {{ draftLangs(row) }} of {{ row.topicKey }}"
                          (click)="openEdit(row)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">edit</span>
                        </button>
                        <button
                          type="button"
                          class="icon-btn"
                          [class.busy]="row.busy"
                          [disabled]="row.busy"
                          title="Regenerate the {{ draftLangs(row) }} of {{ row.topicKey }} from fresh data"
                          (click)="regenerate(row)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">
                            {{ row.busy ? 'progress_activity' : 'autorenew' }}
                          </span>
                        </button>
                        <button
                          type="button"
                          class="icon-btn ok"
                          [disabled]="row.busy"
                          title="Publish the {{ draftLangs(row) }} of {{ row.topicKey }}"
                          (click)="publish(row)"
                        >
                          <span class="material-symbols-outlined" aria-hidden="true">check</span>
                        </button>
                        <button
                          type="button"
                          class="icon-btn no"
                          [disabled]="row.busy"
                          title="Reject the {{ draftLangs(row) }} of {{ row.topicKey }}"
                          (click)="reject(row)"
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

      /* The two languages share a row, so each title carries its own model/published line. */
      .lang-title {
        line-height: 1.35;
      }
      .lang-meta {
        margin-top: 2px;
        font-size: var(--text-xs);
        opacity: 0.75;
      }

      /* Tints the move by its direction, as the board does — a figure this size is the point. */
      td.up {
        color: var(--color-success);
      }
      td.down {
        color: var(--color-danger);
      }

      .lang-tag {
        margin-inline-end: var(--space-2xs);
        font-size: var(--text-xs);
        color: var(--color-muted);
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

  /** Closes per symbol, loaded on demand so the move column can be computed locally. */
  quotesBySymbol = signal<Record<string, MarketQuote[]>>({});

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
        // The "Regenerating …" note describes work in flight. Once every rewrite has landed it
        // is stale — drop it rather than leave the queue claiming a pass is still running.
        // Error notes never start with "Regenerating", so a failure message survives.
        if (this.inFlight() === 0 && this.message()?.startsWith('Regenerating')) {
          this.message.set(null);
        }
        this.loadMoves();
        this.schedulePolling();
      },
      error: (error) => console.error('Failed to load articles:', error),
    });
  }

  /**
   * Fetch the closes behind the Move column, once per symbol. The move is computed locally
   * from them, so a symbol already held is never re-fetched — the list reloads on every
   * publish, reject and realtime push, and the quotes are the same fixed history each time.
   *
   * A symbol with no instrument, or a failed read, is recorded as an empty window rather than
   * left absent: absent would mean "not tried yet" and the poller would retry it forever.
   */
  private loadMoves() {
    const sessions = new Map<string, string[]>();
    for (const article of this.articles()) {
      const symbol = symbolOf(article.topicKey);
      const dates = sessions.get(symbol) ?? [];
      dates.push(sessionDateOf(article.topicKey));
      sessions.set(symbol, dates);
    }

    const pending = [...sessions.entries()].filter(
      ([symbol]) => this.quotesBySymbol()[symbol] === undefined,
    );
    if (pending.length === 0) return;

    for (const [symbol] of pending) {
      this.quotesBySymbol.update((closes) => ({ ...closes, [symbol]: [] }));
    }

    this.api.getInstruments().subscribe({
      next: (instruments) => {
        for (const [symbol, dates] of pending) {
          const instrument = instruments.find((i) => i.symbol === symbol);
          if (!instrument) continue;

          const sorted = [...dates].sort();
          this.api
            .getQuotes(instrument.id, shiftDays(sorted[0], -QUOTE_WINDOW_DAYS), sorted[sorted.length - 1])
            .subscribe({
              next: (quotes) =>
                this.quotesBySymbol.update((closes) => ({ ...closes, [symbol]: quotes })),
              error: (error) =>
                console.error(`Failed to load quotes for ${symbol}:`, error),
            });
        }
      },
      error: (error) => console.error('Failed to load instruments:', error),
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

  /**
   * The languages worth a column, from what is actually on screen — filtering to FR collapses
   * the row to one title rather than leaving an empty column. EN and FR lead in that order so
   * the columns do not swap between loads.
   */
  readonly languageColumns = computed(() => {
    const present = new Set(this.filtered().map((a) => a.language));
    const extra = [...present].filter((l) => l !== 'en' && l !== 'fr').sort();
    return ['en', 'fr'].filter((l) => present.has(l)).concat(extra);
  });

  /** One row per topic: the same subject's notes side by side, with the move that earned them. */
  readonly topics = computed<TopicRow[]>(() => {
    const columns = this.languageColumns();
    const closes = this.quotesBySymbol();
    const grouped = new Map<string, MarketArticle[]>();

    for (const article of this.filtered()) {
      const list = grouped.get(article.topicKey) ?? [];
      list.push(article);
      grouped.set(article.topicKey, list);
    }

    return [...grouped.entries()].map(([topicKey, list]) => {
      const byLanguage: Record<string, MarketArticle | undefined> = {};
      for (const article of list) byLanguage[article.language] = article;

      return {
        topicKey,
        symbol: symbolOf(topicKey),
        sessionDate: sessionDateOf(topicKey),
        byLanguage,
        movePct: sessionMovePct(closes[symbolOf(topicKey)] ?? [], sessionDateOf(topicKey)),
        busy: list.some((a) => a.regeneratingAt !== null),
      };
    });
  });

  /** Distinct topics across every row, whatever the filters — the denominator of the count. */
  topicCount = computed(() => new Set(this.articles().map((a) => a.topicKey)).size);

  /** The signed move, or an em dash when it cannot be computed. Never a silent zero. */
  moveLabel(row: TopicRow): string {
    if (row.movePct === null) return '—';
    const sign = row.movePct > 0 ? '+' : '';
    return `${sign}${row.movePct.toFixed(2)}%`;
  }

  /**
   * The languages an action would act on: the topic's drafts, in column order. Every action on
   * a row is one button and reaches every draft, because the API edits one article at a time —
   * a published or rejected row is content, not a work in progress, and the API refuses it.
   */
  draftsOf(row: TopicRow): MarketArticle[] {
    return this.languageColumns()
      .map((lang) => row.byLanguage[lang])
      .filter((a): a is MarketArticle => a !== undefined && a.status === 'draft');
  }

  /** The languages named in a button's title, so a fan-out is never a surprise. */
  draftLangs(row: TopicRow): string {
    return this.draftsOf(row)
      .map((a) => a.language.toUpperCase())
      .join(' + ');
  }

  /**
   * Edit opens the review dialog with the topic's DRAFT languages, so the notes are read
   * against each other and saved together. A save closes it with `true` and the list reloads.
   */
  openEdit(row: TopicRow) {
    const articles = this.draftsOf(row);
    if (articles.length === 0) return;

    const ref = this.dialog.open(ArticleEditDialogComponent, {
      data: { topicKey: row.topicKey, sessionDate: row.sessionDate, movePct: row.movePct, articles },
      width: '1200px',
      maxWidth: '96vw',
    });
    ref.afterClosed().subscribe((saved) => {
      if (saved) this.load();
    });
  }

  publish(row: TopicRow) {
    this.onDrafts(row, (article) => this.api.publishArticle(article.id), 'publish');
  }

  reject(row: TopicRow) {
    this.onDrafts(row, (article) => this.api.rejectArticle(article.id), 'reject');
  }

  /**
   * One review decision across the topic's drafts. The queue reloads whichever way it goes —
   * a partial failure has to leave the list showing what actually landed, not a guess.
   */
  private onDrafts(
    row: TopicRow,
    action: (article: MarketArticle) => Observable<MarketArticle>,
    verb: string,
  ) {
    const targets = this.draftsOf(row);
    if (targets.length === 0) return;

    forkJoin(targets.map(action)).subscribe({
      next: () => this.load(),
      error: (error) => {
        console.error(`Failed to ${verb} ${row.topicKey}:`, error);
        this.load();
      },
    });
  }

  /**
   * Queue a rewrite of the topic's drafts against data read now. The API answers immediately;
   * each row then carries its own in-flight marker and the poller watches for it to clear.
   * A language already being rewritten is skipped — the API would refuse a second pass.
   */
  regenerate(row: TopicRow) {
    const targets = this.draftsOf(row).filter((article) => !this.isRegenerating(article));
    if (targets.length === 0) return;

    this.message.set(null);

    forkJoin(targets.map((article) => this.api.regenerateArticle(article.id))).subscribe({
      next: (rewritten) => {
        // Show the markers at once rather than waiting for the next poll.
        this.articles.update((articles) =>
          articles.map((a) => rewritten.find((r) => r.id === a.id) ?? a),
        );
        this.schedulePolling();
        this.message.set(
          `Regenerating ${this.draftLangs(row)} of ${row.topicKey} — one full LLM pass each.`,
        );
      },
      error: (error) => {
        this.message.set(error?.message ?? 'Could not queue the regeneration.');
        console.error('Failed to queue article regeneration:', error);
        this.load();
      },
    });
  }
}
