import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { forkJoin, of, switchMap, throwError } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { MarketService } from '@core/market.service';
import { InterceptedError } from '@core/interceptors/error.interceptor';
import { MarketArticle } from '@shared/models/market.model';
import { HeaderComponent } from '@shared/components/header/header.component';
import {
  alsoInteresting,
  articleDate,
  articleInstruments,
  articleSources,
  articleSymbol,
  excerpt,
  relatedArticles,
} from './market-metrics';

const RAIL_COUNT = 5;
const BELOW_COUNT = 2;

/**
 * One AI-written market article. The page is the article and nothing else: no variation
 * board, no movers. The rails are independent of the quotes — an article is written on
 * its own publication date, which is not today's move.
 */
@Component({
  selector: 'app-market-article-detail',
  imports: [HeaderComponent, RouterLink],
  templateUrl: './market-article-detail.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; min-height: 100vh; background: var(--color-background); }

    .shell { max-width: 1200px; margin: 0 auto; padding: var(--space-lg); }

    /* The same pill as the news article detail page — one back affordance, not two designs. */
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

    .layout {
      display: grid; grid-template-columns: minmax(0, 1fr) 300px;
      gap: var(--space-xl); align-items: start;
    }
    @media (max-width: 900px) { .layout { grid-template-columns: minmax(0, 1fr); } }

    .article h1 {
      font-family: var(--font-heading); font-size: 2rem; line-height: 1.2;
      margin: var(--space-sm) 0 var(--space-md);
    }
    .meta { display: flex; flex-wrap: wrap; gap: var(--space-sm); align-items: center; }
    .chip {
      padding: 2px var(--space-sm); font-size: 0.75rem; letter-spacing: 0.04em;
      text-transform: uppercase; color: var(--color-muted);
      background: var(--color-divider); border-radius: var(--shape-corner-full);
    }
    .date { color: var(--color-muted); font-size: 0.875rem; }

    .body { line-height: 1.7; }
    .body h2 { font-family: var(--font-heading); margin-top: var(--space-lg); }
    .body :is(h2, h3) { scroll-margin-top: var(--space-lg); }

    h2.section {
      font-family: var(--font-heading); font-size: 1rem; margin: 0 0 var(--space-md);
      text-transform: uppercase; letter-spacing: 0.06em; color: var(--color-muted);
    }

    .rail { position: sticky; top: var(--space-lg); }
    .below-list { display: grid; gap: var(--space-sm); grid-template-columns: repeat(auto-fit, minmax(260px, 1fr)); }

    /* The rail is a plain list, not a stack of cards: headline, preview, hairline between. */
    .rail-title {
      font-family: var(--font-heading); font-size: 1.125rem; font-weight: 700;
      margin: 0 0 var(--space-sm); color: var(--color-foreground);
    }
    .rail-list { list-style: none; margin: 0; padding: 0; }
    .rail-list li + li { border-top: 1px solid var(--color-divider); }
    .rail-item {
      display: grid; gap: 6px; padding: var(--space-md) 0;
      color: inherit; text-decoration: none;
    }
    .rail-date { font-size: 0.75rem; color: var(--color-muted); }
    .rail-headline { font-size: 0.9375rem; font-weight: 700; line-height: 1.3; }
    .rail-item:hover .rail-headline { color: var(--color-accent); text-decoration: underline; }
    .rail-excerpt { font-size: 0.8125rem; line-height: 1.5; color: var(--color-muted); }

    .card {
      display: -webkit-box; -webkit-line-clamp: 3; -webkit-box-orient: vertical;
      overflow: hidden;
      padding: var(--space-md); color: inherit; text-decoration: none;
      border: 1px solid var(--color-border); border-radius: var(--shape-corner-medium);
      box-shadow: var(--shadow-sm);
    }
    .card:hover { border-color: var(--color-accent); }
    .card .symbol {
      font-size: 0.75rem; color: var(--color-muted); text-transform: uppercase;
      display: block; margin-bottom: 4px;
    }
    .card .title { font-weight: 600; line-height: 1.35; }
    .card .date { display: block; margin-top: var(--space-xs); font-size: 0.75rem; }

    .below, .sources { margin-top: var(--space-2xl); }
    .sources ol { margin: 0; padding-left: var(--space-lg); display: grid; gap: var(--space-xs); }
    .sources a { color: var(--color-accent); overflow-wrap: anywhere; }

    .state { padding: var(--space-3xl) 0; color: var(--color-muted); }
  `],
})
export class MarketArticleDetailComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly market = inject(MarketService);

  protected readonly article = signal<MarketArticle | null>(null);
  protected readonly all = signal<MarketArticle[]>([]);
  protected readonly loading = signal(true);
  protected readonly notFound = signal(false);

  /**
   * The published list is fetched once for both languages, so the rails narrow it to the
   * article's own language — an English note should not suggest French ones.
   */
  private readonly corpus = computed(() => {
    const current = this.article();
    const all = this.all();
    return current ? all.filter(a => a.language === current.language) : all;
  });

  protected readonly rail = computed(() => {
    const current = this.article();
    return current ? relatedArticles(this.corpus(), current, RAIL_COUNT) : [];
  });

  protected readonly below = computed(() => {
    const current = this.article();
    return current ? alsoInteresting(this.corpus(), current, this.rail(), BELOW_COUNT) : [];
  });

  protected readonly sources = computed(() => {
    const current = this.article();
    return current ? articleSources(current) : [];
  });

  protected readonly instruments = computed(() => {
    const current = this.article();
    return current ? articleInstruments(current) : [];
  });

  protected readonly symbol = computed(() => {
    const current = this.article();
    return current ? articleSymbol(current) : '';
  });

  ngOnInit(): void {
    // Subscribed to the params, not read from a snapshot: clicking a rail item changes only
    // the :id, and Angular reuses this component instance for that. A snapshot would leave
    // the previous article on screen under a new URL — a link that looks dead.
    this.route.paramMap
      .pipe(
        switchMap(params => {
          const id = params.get('id');
          if (!id) {
            this.article.set(null);
            this.notFound.set(true);
            this.loading.set(false);
            return of(null);
          }

          this.loading.set(true);
          this.notFound.set(false);

          // Both legs at once: the article, and the published list its rails are drawn from.
          // The list leg failing must not hide the article — the rails are decoration, the text is not.
          //
          // The error arriving here has already been through errorInterceptor, which replaced
          // the HttpErrorResponse with a plain Error; it carries the status across, and that
          // is what a 404 has to be recognised by.
          return forkJoin({
            article: this.market.getPublishedArticle(id).pipe(
              catchError((error: InterceptedError) =>
                error.status === 404 ? of(null) : throwError(() => error),
              ),
            ),
            all: this.market.getPublishedArticles().pipe(catchError(() => of([] as MarketArticle[]))),
          });
        }),
      )
      .subscribe(result => {
        if (result === null) return;
        this.all.set(result.all);
        this.article.set(result.article);
        this.notFound.set(result.article === null);
        this.loading.set(false);
      });
  }

  /** Same as the news article detail page: a button, not a link, so the two pages behave alike. */
  protected goBack(): void {
    this.router.navigate(['/markets']);
  }

  /**
   * The session the note is about, not the day it was published. The markets rail is keyed on
   * this same date — it is the subject — so showing `publishedAt` here would put two different
   * dates in the same slot on two pages a click apart.
   */
  protected sessionOf(article: MarketArticle): string {
    return articleDate(article);
  }

  /** Template-facing: a card shows the ticker it was written about. */
  protected symbolOf(article: MarketArticle): string {
    return articleSymbol(article);
  }

  /** Template-facing: plain-text preview under each rail headline. */
  protected previewOf(article: MarketArticle): string {
    return excerpt(article.body);
  }
}