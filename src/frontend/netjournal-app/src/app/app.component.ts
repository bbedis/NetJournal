import { Component, OnInit, inject, signal, ChangeDetectionStrategy } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { RealtimeService } from '@core/realtime.service';
import { NewArticlesBannerComponent } from '@shared/components/new-articles-banner/new-articles-banner.component';

// The three palettes the console ships. Each is a token set in styles.scss selected by
// [data-palette] on <html>; the switcher only moves that attribute and remembers it.
const PALETTES = [
  { id: 'ink', label: 'Ink', dot: '#22C55E' },
  { id: 'paper', label: 'Paper', dot: '#C2410C' },
  { id: 'lagoon', label: 'Lagoon', dot: '#FBBF24' },
] as const;

type PaletteId = (typeof PALETTES)[number]['id'];

const STORAGE_KEY = 'nj-palette';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, NewArticlesBannerComponent],
  template: `
    <router-outlet></router-outlet>

    <app-new-articles-banner></app-new-articles-banner>

    <div class="palette-switch" role="group" aria-label="Colour palette">
      @for (p of palettes; track p.id) {
        <button
          type="button"
          class="swatch"
          [class.is-active]="palette() === p.id"
          [attr.aria-pressed]="palette() === p.id"
          [attr.aria-label]="p.label"
          [attr.title]="p.label"
          (click)="setPalette(p.id)"
        >
          <span class="dot" [style.background]="p.dot" aria-hidden="true"></span>
        </button>
      }
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [`
    :host {
      display: block;
      min-height: 100vh;
    }

    .palette-switch {
      position: fixed;
      right: var(--space-lg);
      bottom: var(--space-lg);
      display: flex;
      gap: var(--space-xs);
      padding: var(--space-xs);
      background: var(--color-primary);
      border: 1px solid var(--color-border);
      border-radius: 999px;
      box-shadow: var(--shadow-lg);
      z-index: 20;
    }

    .swatch {
      display: grid;
      place-items: center;
      width: 28px;
      height: 28px;
      padding: 0;
      background: transparent;
      border: 1px solid transparent;
      border-radius: 50%;
      cursor: pointer;
    }

    .swatch.is-active {
      border-color: var(--color-foreground);
    }

    .dot {
      width: 14px;
      height: 14px;
      border-radius: 50%;
    }
  `]
})
export class AppComponent implements OnInit {
  readonly palettes = PALETTES;

  private readonly realtime = inject(RealtimeService);

  readonly palette = signal<PaletteId>(this.storedPalette());

  ngOnInit(): void {
    this.applyPalette(this.palette());
    // Start the live channel at boot, like the admin console does: a broker that is down
    // costs freshness and nothing else — every view loads on its own.
    this.realtime.connect();
  }

  setPalette(id: PaletteId): void {
    this.palette.set(id);
    this.applyPalette(id);
    // Private-mode browsers throw on write; the app still works, it just forgets.
    try {
      localStorage.setItem(STORAGE_KEY, id);
    } catch {
      /* not persisted */
    }
  }

  private applyPalette(id: PaletteId): void {
    document.documentElement.setAttribute('data-palette', id);
  }

  private storedPalette(): PaletteId {
    try {
      const saved = localStorage.getItem(STORAGE_KEY) as PaletteId | null;
      if (saved && PALETTES.some((p) => p.id === saved)) return saved;
    } catch {
      /* no stored preference */
    }
    return 'ink';
  }
}