import {
  Component,
  Inject,
  computed,
  inject,
  signal,
  ChangeDetectionStrategy,
  type WritableSignal,
} from '@angular/core';
import { UpperCasePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { CKEditorModule } from '@ckeditor/ckeditor5-angular';
import { Bold, ClassicEditor, Essentials, Heading, Italic, Link, List, Paragraph } from 'ckeditor5';
import { forkJoin } from 'rxjs';
import { MarketApiService, MarketArticle } from '../../core/market-api.service';
import { renderArticleBody } from '../../core/market-format';

// Review modal: open from a topic's Edit button.
//
// Every language of the topic is edited here, side by side. The two notes are meant to say the
// same thing in two languages, so reading them in separate dialogs hid a drift between them —
// and a figure that is wrong in one is wrong in the other.
//
// The editor follows the data, not the other way round. New articles are HTML fragments
// (the prompt asks for <h1> + <h2>–<h6>), so those get a rich-text editor. Bodies written
// before that change are markdown — **bold**, ### headings, "- " bullets — and an HTML editor
// would normalise them on save and the queue would then show its tags literally. Those keep
// the markdown source and the renderer the queue uses, so the preview cannot flatter the body.
const HTML_EDITOR_CONFIG = {
  // Required since CKEditor 5 v44: without it the editor throws `license-key-missing` and
  // refuses to build, leaving an empty pane. 'GPL' is valid only for the self-hosted npm
  // distribution (this project) and not for the CDN build; it shows a "Powered by CKEditor"
  // badge in the editor area.
  licenseKey: 'GPL',
  plugins: [Essentials, Heading, Bold, Italic, List, Paragraph, Link],
  toolbar: [
    'heading',
    '|',
    'bold',
    'italic',
    '|',
    'bulletedList',
    'numberedList',
    '|',
    'link',
    '|',
    'undo',
    'redo',
  ],
};

/** A body is HTML when it opens with a tag; anything else is markdown. */
const looksLikeHtml = (body: string) => /^\s*</.test(body);

/** What the queue hands the dialog: one topic, every language it has, and the move behind it. */
export interface ArticleEditData {
  topicKey: string;
  sessionDate: string;
  movePct: number | null;
  articles: MarketArticle[];
}

/** One language's editable copy. The signals are per language, so typing in one never touches the other. */
interface LangDraft {
  article: MarketArticle;
  title: WritableSignal<string>;
  body: WritableSignal<string>;
  /** Decided once, from the stored body: an editor must not swap under the reviewer. */
  isHtml: boolean;
}

@Component({
  selector: 'app-article-edit-dialog',
  standalone: true,
  imports: [UpperCasePipe, FormsModule, MatDialogModule, MatButtonModule, CKEditorModule],
  template: `
    <h2 mat-dialog-title>
      {{ data.topicKey }}
      @if (data.movePct !== null) {
        <span class="move" [class.up]="data.movePct > 0" [class.down]="data.movePct < 0">
          {{ data.movePct > 0 ? '+' : '' }}{{ data.movePct.toFixed(2) }}%
        </span>
      }
    </h2>

    <mat-dialog-content>
      <!--
        A plain toggle, not mat-tab-group: Material's tab body attaches its projected content
        after the child's ngAfterViewInit, and CKEditor builds its editor in that hook, so
        inside a tab it throws editor-source-element-not-attached and renders nothing.
      -->
      <div class="view-toggle">
        <button
          type="button"
          class="view-btn"
          [class.on]="view() === 'edit'"
          (click)="view.set('edit')"
        >
          Edit
        </button>
        <button
          type="button"
          class="view-btn"
          [class.on]="view() === 'preview'"
          (click)="view.set('preview')"
        >
          Preview
        </button>
      </div>

      <div class="languages">
        @for (draft of drafts(); track draft.article.id) {
          <section class="language">
            <h3 class="lang-head">{{ draft.article.language | uppercase }}</h3>

            <label class="field">
              <span class="field-label">Title</span>
              <input
                type="text"
                [ngModel]="draft.title()"
                (ngModelChange)="draft.title.set($event)"
              />
            </label>

            @if (view() === 'edit') {
              @if (draft.isHtml) {
                <ckeditor
                  class="source"
                  [editor]="htmlEditor"
                  [config]="htmlEditorConfig"
                  [ngModel]="draft.body()"
                  (ngModelChange)="draft.body.set($event)"
                ></ckeditor>
              } @else {
                <textarea
                  class="source"
                  rows="18"
                  aria-label="Article body (markdown)"
                  [ngModel]="draft.body()"
                  (ngModelChange)="draft.body.set($event)"
                ></textarea>
              }
            } @else {
              <div class="article-preview" [innerHTML]="previewOf(draft)"></div>
            }
          </section>
        }
      </div>

      @if (error(); as message) {
        <p class="error" role="alert">{{ message }}</p>
      }
    </mat-dialog-content>

    <mat-dialog-actions>
      <button mat-button color="primary" (click)="save()" [disabled]="!dirty() || saving()">
        {{ saving() ? 'Saving…' : 'Save' }}
      </button>
      <button mat-button (click)="ref.close()">Cancel</button>
    </mat-dialog-actions>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [
    `
      .move {
        margin-inline-start: var(--space-sm);
        font: 600 var(--text-md) / 1 var(--font-mono);
      }
      .move.up {
        color: var(--color-success);
      }
      .move.down {
        color: var(--color-danger);
      }

      /* One column per language; they collapse to a single column on a narrow screen. */
      .languages {
        display: grid;
        grid-template-columns: repeat(auto-fit, minmax(360px, 1fr));
        gap: var(--space-md);
      }

      .language {
        min-width: 0;
      }

      .lang-head {
        margin: 0 0 var(--space-sm);
        font: 600 var(--text-sm) / 1 var(--font-body);
        letter-spacing: 0.04em;
        color: var(--color-muted);
      }

      .field {
        display: flex;
        flex-direction: column;
        gap: var(--space-2xs);
        margin-bottom: var(--space-md);
      }

      .view-toggle {
        display: flex;
        gap: var(--space-2xs);
        margin-bottom: var(--space-sm);
      }

      .view-btn {
        font: 500 var(--text-sm) / 1 var(--font-body);
        padding: var(--space-2xs) var(--space-md);
        border: 1px solid var(--color-border);
        border-radius: var(--radius-md);
        background: var(--color-surface);
        color: var(--color-foreground);
        cursor: pointer;
      }

      .view-btn.on {
        border-color: var(--color-primary);
        color: var(--color-primary);
      }

      .source {
        width: 100%;
        box-sizing: border-box;
      }

      textarea.source {
        border: 1px solid var(--color-border);
        border-radius: var(--radius-md);
        background: var(--color-surface);
        color: var(--color-foreground);
        font: 400 var(--text-sm) / 1.6 var(--font-mono);
        padding: var(--space-md);
        resize: vertical;
      }

      textarea.source:focus {
        border-color: var(--color-primary);
        outline: none;
      }

      /* The preview is prose, so it leaves the mono face the markdown source uses. */
      .article-preview {
        font-family: var(--font-body);
      }
      .article-preview h1 {
        font-size: var(--text-lg);
        margin: 0 0 var(--space-md);
      }
      .article-preview h2 {
        font-size: var(--text-md);
        margin: var(--space-lg) 0 var(--space-2xs);
      }
      .article-preview h3 {
        font-size: var(--text-md);
        margin: var(--space-md) 0 var(--space-2xs);
      }
      .article-preview p {
        margin: 0 0 var(--space-sm);
      }
      .article-preview ul,
      .article-preview ol {
        margin: 0 0 var(--space-sm);
        padding-left: var(--space-lg);
      }
      .article-preview hr {
        border: 0;
        border-top: 1px solid var(--color-border);
        margin: var(--space-md) 0;
      }

      .error {
        color: var(--color-danger);
        font-size: var(--text-sm);
        margin: var(--space-sm) 0 0;
      }
    `,
  ],
})
export class ArticleEditDialogComponent {
  private api = inject(MarketApiService);

  drafts = signal<LangDraft[]>([]);
  saving = signal(false);
  error = signal<string | null>(null);

  /** Which pane the reviewer is looking at. Opens on the source, not the preview. */
  view = signal<'edit' | 'preview'>('edit');

  readonly htmlEditor = ClassicEditor;
  readonly htmlEditorConfig = HTML_EDITOR_CONFIG;

  /** Bound as a field so the template can call it. */
  render = renderArticleBody;

  /** HTML is shown as stored; markdown goes through the same renderer the queue uses. */
  previewOf(draft: LangDraft): string {
    return draft.isHtml ? draft.body() : this.render(draft.body());
  }

  /** Save is disabled until something actually changed — a no-op PUT would still write a row. */
  dirty = computed(() =>
    this.drafts().some(
      (draft) =>
        draft.title() !== draft.article.title || draft.body() !== draft.article.body,
    ),
  );

  constructor(
    public ref: MatDialogRef<ArticleEditDialogComponent>,
    @Inject(MAT_DIALOG_DATA) public data: ArticleEditData,
  ) {
    this.drafts.set(
      data.articles.map((article) => ({
        article,
        title: signal(article.title),
        body: signal(article.body),
        isHtml: looksLikeHtml(article.body),
      })),
    );
  }

  save() {
    if (this.saving()) return;

    const changed = this.drafts().filter(
      (draft) =>
        draft.title() !== draft.article.title || draft.body() !== draft.article.body,
    );
    if (changed.length === 0) return;

    this.saving.set(true);
    this.error.set(null);

    forkJoin(
      changed.map((draft) =>
        this.api.updateArticle(draft.article.id, {
          title: draft.title(),
          body: draft.body(),
        }),
      ),
    ).subscribe({
      next: () => this.ref.close(true),
      error: (error) => {
        this.saving.set(false);
        this.error.set(error?.message ?? 'Save failed.');
      },
    });
  }
}