import { Component, ChangeDetectionStrategy } from '@angular/core';
import { RouterModule } from '@angular/router';
import { MatToolbarModule } from '@angular/material/toolbar';

// One header for every page. It used to be hand-copied into each feature template, and the
// two copies drifted (different padding, and the brand was a plain <span> on the search page
// so the logo did not navigate). Project page-specific controls into the right-hand slot.
@Component({
  selector: 'app-header',
  imports: [RouterModule, MatToolbarModule],
  templateUrl: './header.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host {
      display: block;
    }

    .header-toolbar {
      background: var(--color-primary);
      border-bottom: 1px solid var(--color-border);
      padding: var(--space-md) var(--space-lg);
    }

    .brand {
      display: inline-flex;
      align-items: center;
      gap: var(--space-sm);
      color: var(--color-foreground);
      font-size: 1.125rem;
      font-weight: 700;
      text-decoration: none;
      transition: color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .brand .material-icons {
      color: var(--color-accent);
    }

    .brand:hover {
      color: var(--color-accent);
    }

    .nav {
      display: inline-flex;
      gap: var(--space-md);
      margin-left: var(--space-lg);
    }

    .nav a {
      color: var(--color-muted);
      text-decoration: none;
      font-size: 0.9375rem;
      transition: color var(--motion-duration-short) var(--motion-standard-decelerate);
    }

    .nav a:hover {
      color: var(--color-foreground);
    }

    .nav a.is-active {
      color: var(--color-accent);
    }

    .spacer {
      flex: 1;
    }
  `]
})
export class HeaderComponent {}