import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import { RealtimeService } from '@core/realtime.service';
import { SearchStateService } from '@core/search-state.service';

/**
 * The non-blocking "N new articles" notice. It never interrupts a search in progress: no
 * focus stealing, no overlay of the results — a fixed strip the reader chooses to act on.
 * "Go home" navigates to the search page, or re-runs the current query in place when the
 * reader is already there; dismiss (or either action) acknowledges the pending count.
 */
@Component({
  selector: 'app-new-articles-banner',
  imports: [],
  templateUrl: './new-articles-banner.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host {
      position: fixed;
      top: var(--space-lg);
      left: 50%;
      transform: translateX(-50%);
      z-index: 30;
    }

    .banner {
      display: flex;
      align-items: center;
      gap: var(--space-md);
      padding: var(--space-sm) var(--space-md);
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-full);
      box-shadow: var(--shadow-lg);
      font-size: 0.875rem;
    }

    .go {
      background: none;
      border: 1px solid var(--color-accent);
      color: var(--color-accent);
      padding: 2px 12px;
      border-radius: var(--shape-corner-full);
      cursor: pointer;
      font: inherit;
      font-size: 0.8125rem;
    }

    .dismiss {
      background: none;
      border: none;
      color: var(--color-muted);
      cursor: pointer;
      font: inherit;
      line-height: 1;
      padding: 0 2px;
    }
  `],
})
export class NewArticlesBannerComponent {
  private readonly realtime = inject(RealtimeService);
  private readonly router = inject(Router);
  private readonly state = inject(SearchStateService);

  readonly newArticles = this.realtime.newArticles;

  goHome(): void {
    const onSearch = this.router.url.split('?')[0] === '/search';
    if (onSearch) {
      // Already home: re-run the current query in place rather than reload the whole page.
      this.state.requestRefresh();
    } else {
      this.router.navigate(['/search']);
    }
    this.realtime.acknowledgeArticles();
  }

  dismiss(): void {
    this.realtime.acknowledgeArticles();
  }
}