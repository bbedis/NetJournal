import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { RealtimeService } from '@core/realtime.service';
import { SearchStateService } from '@core/search-state.service';

/**
 * The non-blocking "N new articles" notice. It never interrupts a search in progress: no
 * focus stealing, no overlay of the results — a fixed card at the bottom right the reader
 * chooses to act on. "Go home" navigates to the search page, or re-runs the current query
 * in place when the reader is already there; dismiss (or either action) acknowledges the
 * pending count. Motion: the pill slides in at mount (@starting-style), and while the
 * notice is up the count rides a split-flap airport-board wave — every letter flips on
 * its plate, staggered, looping. The global prefers-reduced-motion block in styles.scss
 * flattens the loop to a single frame.
 */
@Component({
  selector: 'app-new-articles-banner',
  imports: [],
  templateUrl: './new-articles-banner.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host {
      position: fixed;
      right: var(--space-lg);
      bottom: var(--space-lg);
      z-index: 30;
    }

    .banner {
      display: flex;
      align-items: center;
      gap: var(--space-sm);
      padding: var(--space-sm) var(--space-md);
      background: var(--color-secondary);
      border: 1px solid var(--color-border);
      border-radius: var(--shape-corner-full);
      /* accent halo + deep shadow: the old pill (primary on background) was near-invisible */
      box-shadow: 0 0 0 3px var(--color-focus-ring), var(--shadow-xl);
      font-size: 0.875rem;
      opacity: 1;
      transform: translateY(0);
      transition: opacity 400ms ease, transform 400ms ease;

      @starting-style {
        opacity: 0;
        transform: translateY(100%);
      }
    }

    /* accent "live" dot — a pseudo-element so the template and its specs stay untouched */
    .banner::before {
      content: '';
      flex: none;
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: var(--color-accent);
    }

    /* Split-flap adoption: the count rides an airport departure-board wave — every letter
       flips on its plate, staggered by --i, looping while the notice is up. Spaces are
       bare gaps, no plate and no flip. */
    .flap {
      display: inline-flex;
      gap: 3px;
      perspective: 400px;
      /* the reference board is monospaced; uniform glyphs keep the fixed plates even */
      font-family: ui-monospace, "SF Mono", Menlo, Consolas, monospace;
      font-weight: 600;
      letter-spacing: 0;
    }

    .flap b {
      font-weight: inherit;
      display: grid;
      place-items: center;
      width: 1.5em;
      height: 1.9em;
      background: linear-gradient(
        color-mix(in srgb, currentColor 16%, transparent) 0 49%,
        color-mix(in srgb, currentColor 8%, transparent) 51% 100%);
      border-radius: 4px;
      transform-origin: center;
      animation: nj-flap 3.2s ease-in-out infinite;
      animation-delay: calc(var(--i) * 0.12s);
    }

    .flap b.sp {
      background: none;
      width: 0.45em;
      animation: none;
    }

    @keyframes nj-flap {
      0%,
      55%,
      100% {
        transform: rotateX(0);
      }
      62% {
        transform: rotateX(-88deg);
      }
      69% {
        transform: rotateX(0);
      }
      74% {
        transform: rotateX(-25deg);
      }
      79% {
        transform: rotateX(0);
      }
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

  /** The sentence as flip plates: one entry per character, spaces marked for the gap. */
  readonly letters = computed(() => {
    const n = this.realtime.newArticles();
    const text = `${n} new article${n === 1 ? '' : 's'}`;
    return [...text].map((ch, i) => ({ ch, i, sp: ch === ' ' }));
  });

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