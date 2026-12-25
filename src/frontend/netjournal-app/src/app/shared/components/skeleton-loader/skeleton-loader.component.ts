import { Component, ChangeDetectionStrategy } from '@angular/core';

@Component({
  selector: 'app-skeleton-loader',
  template: `
    <div class="skeleton-container" role="status" aria-live="polite">
      <div class="skeleton-line skeleton-title"></div>
      <div class="skeleton-line skeleton-subtitle"></div>
      <div class="skeleton-line skeleton-text"></div>
      <div class="skeleton-line skeleton-text short"></div>
    </div>
  `,
  changeDetection: ChangeDetectionStrategy.Eager,
  styles: [`
    .skeleton-container {
      width: 100%;
      padding: var(--space-md);
    }

    .skeleton-line {
      background: linear-gradient(
        90deg,
        var(--color-secondary) 25%,
        var(--color-border) 50%,
        var(--color-secondary) 75%
      );
      background-size: 200% 100%;
      animation: shimmer 1.5s infinite;
      border-radius: 4px;
      margin-bottom: var(--space-sm);
    }

    .skeleton-title {
      height: 24px;
      width: 70%;
    }

    .skeleton-subtitle {
      height: 16px;
      width: 40%;
      margin-bottom: var(--space-md);
    }

    .skeleton-text {
      height: 14px;
      width: 100%;
    }

    .skeleton-text.short {
      width: 60%;
    }

    @keyframes shimmer {
      0% { background-position: 200% 0; }
      100% { background-position: -200% 0; }
    }
  `]
})
export class SkeletonLoaderComponent {}
