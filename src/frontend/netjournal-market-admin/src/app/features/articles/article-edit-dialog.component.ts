import {
  Component,
  Inject,
  computed,
  inject,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { UpperCasePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';
import { CKEditorModule } from '@ckeditor/ckeditor5-angular';
import { Bold, ClassicEditor, Essentials, Heading, Italic, Link, List, Paragraph } from 'ckeditor5';
import { MarketApiService, MarketArticle } from '../../core/market-api.service';
import { renderArticleBody } from '../../core/market-format';

// Review modal: open from a draft's Edit button.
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

@Component({
  selector: 'app-article-edit-dialog',
  standalone: true,
  imports: [UpperCasePipe, FormsModule, MatDialogModule, MatButtonModule, CKEditorModule],
  template: `
    <h2 mat-dialog-title>{{ data.topicKey }} · {{ data.language | uppercase }}</h2>

    <mat-dialog-content>
      <label class="field">
        <span class="field-label">Title</span>
        <input type="text" [ngModel]="title()" (ngModelChange)="title.set($event)" />
      </label>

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
          {{ isHtml() ? 'Edit (HTML)' : 'Edit (markdown)' }}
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

      @if (view() === 'edit') {
        @if (isHtml()) {
          <ckeditor
            class="source"
            [editor]="htmlEditor"
            [config]="htmlEditorConfig"
            [ngModel]="body()"
            (ngModelChange)="body.set($event)"
          ></ckeditor>
        } @else {
          <textarea
            class="source"
            rows="18"
            aria-label="Article body (markdown)"
            [ngModel]="body()"
            (ngModelChange)="body.set($event)"
          ></textarea>
        }
      } @else {
        <div class="article-preview" [innerHTML]="preview()"></div>
      }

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

  title = signal('');
  body = signal('');
  saving = signal(false);
  error = signal<string | null>(null);

  /** Which pane the reviewer is looking at. Opens on the source, not the preview. */
  view = signal<'edit' | 'preview'>('edit');

  readonly htmlEditor = ClassicEditor;
  readonly htmlEditorConfig = HTML_EDITOR_CONFIG;

  /** Decided once, from the stored body: an editor must not swap under the reviewer. */
  readonly isHtml = computed(() => looksLikeHtml(this.data.body));

  /** Bound as a field so the template can call it. */
  render = renderArticleBody;

  /** HTML is shown as stored; markdown goes through the same renderer the queue uses. */
  preview = computed(() => (this.isHtml() ? this.body() : this.render(this.body())));

  /** Save is disabled until something actually changed — a no-op PUT would still write a row. */
  dirty = computed(() => this.title() !== this.data.title || this.body() !== this.data.body);

  constructor(
    public ref: MatDialogRef<ArticleEditDialogComponent>,
    @Inject(MAT_DIALOG_DATA) public data: MarketArticle,
  ) {
    this.title.set(data.title);
    this.body.set(data.body);
  }

  save() {
    if (this.saving()) return;
    this.saving.set(true);
    this.error.set(null);
    this.api.updateArticle(this.data.id, { title: this.title(), body: this.body() }).subscribe({
      next: () => this.ref.close(true),
      error: (error) => {
        this.saving.set(false);
        this.error.set(error?.message ?? 'Save failed.');
      },
    });
  }
}
