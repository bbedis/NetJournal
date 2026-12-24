import { Component, OnInit, inject, computed, ChangeDetectionStrategy, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { MatIconModule } from '@angular/material/icon';
import { MatChipsModule } from '@angular/material/chips';
import { MatCardModule } from '@angular/material/card';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { ArticleService } from '../../core/article.service';
import { Article } from '../../shared/models/article.model';
import { RelativeDatePipe } from '../../shared/pipes/relative-date.pipe';
import { HeaderComponent } from '../../shared/components/header/header.component';

@Component({
  selector: 'app-article-detail',
  imports: [
    HeaderComponent,
    MatIconModule,
    MatChipsModule,
    MatCardModule,
    MatProgressSpinnerModule,
    RelativeDatePipe,
  ],
  templateUrl: './article-detail.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host {
      display: block;
      min-height: 100vh;
      background: var(--color-background);
    }

    .detail-container {
      max-width: 900px;
      margin: 0 auto;
      padding: var(--space-2xl) var(--space-lg);
    }

    .article-meta {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-md);
      align-items: center;
      margin-bottom: var(--space-lg);
      font-size: 0.875rem;
      color: var(--color-muted);
    }

    .article-meta .source {
      color: var(--color-accent);
      font-weight: 500;
    }

    .article-title {
      font-size: 2rem;
      font-weight: 700;
      color: var(--color-foreground);
      line-height: 1.3;
      margin-bottom: var(--space-lg);
    }

    .article-content {
      font-size: 1rem;
      line-height: 1.8;
      color: var(--color-foreground);
      margin-bottom: var(--space-2xl);
      white-space: pre-wrap;
    }


    .metadata-section {
      margin-bottom: var(--space-xl);
    }

    .metadata-title {
      font-size: 0.875rem;
      font-weight: 500;
      color: var(--color-foreground);
      margin-bottom: var(--space-sm);
      display: flex;
      align-items: center;
      gap: var(--space-xs);
    }

    .metadata-title .material-icons {
      font-size: 18px;
      color: var(--color-muted);
    }

    .metadata-chips {
      display: flex;
      flex-wrap: wrap;
      gap: var(--space-xs);
    }

    .metadata-chip {
      display: inline-flex;
      align-items: center;
      padding: 4px 12px;
      font-size: 0.8125rem;
      color: var(--color-muted);
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: 999px;
    }

    .back-btn {
      display: inline-flex;
      align-items: center;
      gap: var(--space-xs);
      background: none;
      border: 1px solid var(--color-border);
      color: var(--color-muted);
      padding: 8px 16px;
      border-radius: var(--shape-corner-full);
      cursor: pointer;
      font-size: 0.875rem;
      transition: border-color var(--motion-duration-short) var(--motion-standard-decelerate),
        color var(--motion-duration-short) var(--motion-standard-decelerate);
      margin-bottom: var(--space-lg);
    }

    .back-btn:hover {
      border-color: var(--color-accent);
      color: var(--color-accent);
    }

    .external-link {
      display: inline-flex;
      align-items: center;
      gap: var(--space-xs);
      color: var(--color-accent);
      font-weight: 500;
      text-decoration: none;
      padding: 8px 16px;
      border: 1px solid var(--color-accent);
      border-radius: 8px;
      transition: background-color 200ms ease, color 200ms ease;
      margin-bottom: var(--space-xl);
    }

    .external-link:hover {
      background: var(--color-accent);
      color: var(--color-on-accent);
    }

    .loading-state {
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      min-height: 400px;
      gap: var(--space-md);
      color: var(--color-muted);
    }

    @media (max-width: 768px) {
      .article-title {
        font-size: 1.5rem;
      }
      .detail-container {
        padding: var(--space-lg) var(--space-md);
      }
    }
  `]
})
export class ArticleDetailComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly articleService = inject(ArticleService);

  readonly article = signal<Article | null>(null);
  readonly isLoading = signal(false);

  // Some sources store markup, others plain text. Plain text keeps the text
  // binding so its line breaks survive; markup is rendered (Angular sanitizes
  // innerHTML bindings by default).
  readonly isRichText = computed(() => /<[a-z][^>]*>/i.test(this.article()?.content ?? ''));

  ngOnInit(): void {
    const id = this.route.snapshot.paramMap.get('id');
    if (!id) {
      this.router.navigate(['/search']);
      return;
    }

    this.isLoading.set(true);
    this.articleService.getById(id).subscribe({
      next: (article) => this.article.set(article),
      error: () => this.router.navigate(['/search']),
      complete: () => this.isLoading.set(false),
    });
  }

  goBack(): void {
    this.router.navigate(['/search']);
  }
}
