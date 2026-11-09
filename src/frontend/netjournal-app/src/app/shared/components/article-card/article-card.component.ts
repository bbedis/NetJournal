import { Component, input, output } from '@angular/core';
import { Article } from '../../models/article.model';
import { RelativeDatePipe } from '../../pipes/relative-date.pipe';
import { NgClass } from '@angular/common';

@Component({
  selector: 'app-article-card',
  imports: [RelativeDatePipe, NgClass],
  templateUrl: './article-card.component.html',
  styles: [`
    :host {
      display: block;
      background: var(--color-secondary);
      border: 1px solid var(--color-border);
      border-radius: 12px;
      padding: var(--space-lg);
      transition: all 200ms ease;
      cursor: pointer;
    }

    :host:hover {
      box-shadow: var(--shadow-lg);
      transform: translateY(-2px);
    }

    .card-header {
      display: flex;
      align-items: flex-start;
      gap: var(--space-sm);
      margin-bottom: var(--space-sm);
    }

    .card-source {
      font-size: 0.75rem;
      color: var(--color-accent);
      font-weight: 500;
      text-transform: uppercase;
      letter-spacing: 0.05em;
      white-space: nowrap;
      flex-shrink: 0;
    }

    .card-date {
      font-size: 0.75rem;
      color: var(--color-muted);
      flex-shrink: 0;
    }

    .card-title {
      font-size: 1.125rem;
      font-weight: 600;
      color: var(--color-foreground);
      margin-bottom: var(--space-sm);
      line-height: 1.4;
      display: -webkit-box;
      -webkit-line-clamp: 3;
      -webkit-box-orient: vertical;
      overflow: hidden;
    }

    .card-content {
      font-size: 0.875rem;
      color: var(--color-muted);
      margin-bottom: var(--space-md);
      display: -webkit-box;
      -webkit-line-clamp: 2;
      -webkit-box-orient: vertical;
      overflow: hidden;
    }

    .card-tags {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-xs);
      margin-bottom: var(--space-md);
    }

    .card-footer {
      display: flex;
      justify-content: space-between;
      align-items: center;
    }

    .card-company {
      font-size: 0.875rem;
      color: var(--color-muted);
    }

    .card-link {
      display: inline-flex;
      align-items: center;
      gap: var(--space-xs);
      color: var(--color-accent);
      font-size: 0.875rem;
      font-weight: 500;
      text-decoration: none;
      transition: opacity 200ms ease;
      cursor: pointer;
    }

    .card-link:hover {
      opacity: 0.8;
    }

    .tag-chip {
      display: inline-flex;
      align-items: center;
      padding: 2px 8px;
      font-size: 0.75rem;
      color: var(--color-muted);
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: 999px;
      white-space: nowrap;
    }

    @media (max-width: 768px) {
      :host {
        padding: var(--space-md);
      }
    }
  `]
})
export class ArticleCardComponent {
  readonly article = input.required<Article>();
  readonly selected = input(false, { transform: (v: boolean) => !!v });
  readonly select = output<void>();
  readonly view = output<void>();

  get tags(): string[] {
    const a = this.article();
    return [...(a.metadata.Tags ?? []), ...(a.metadata.Companies ?? [])].slice(0, 4);
  }
}
