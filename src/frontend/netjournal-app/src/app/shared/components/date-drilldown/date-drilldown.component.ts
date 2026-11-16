import { ChangeDetectionStrategy, Component, inject, computed, signal } from '@angular/core';
import { SearchStateService } from '@core/search-state.service';

/**
 * Date drilldown tree (year → month → day) — the UI half of the unified filter
 * model (design REV 2026-11-15). The children of a node always come from the
 * facets of the LAST search response (they reflect the filtered set, exactly
 * like the keyword chips); clicking a node only writes the state — the search
 * re-fire is owned by the search page's effect, never by this component.
 *
 * Unified-model consequences, mirroring the keyword chips:
 * - a re-click on the selected node DESELECTS that level (children collapse);
 * - selecting a parent clears its children (see SearchStateService cascade).
 */
interface DateNode {
  level: 1 | 2 | 3; // year | month | day
  value: number;
}

@Component({
  selector: 'app-date-drilldown',
  templateUrl: './date-drilldown.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .date-section {
      margin-bottom: var(--space-lg);
    }

    .filter-header {
      display: flex;
      align-items: center;
      gap: var(--space-sm);
      font-size: 0.875rem;
      font-weight: 600;
      color: var(--color-foreground);
      margin-bottom: var(--space-sm);
      text-transform: uppercase;
      letter-spacing: 0.05em;
    }

    .filter-header .material-icons {
      font-size: 18px;
      color: var(--color-accent);
    }

    .date-tree {
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .children {
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .children.lvl2 {
      padding-left: 14px;
    }

    .children.lvl3 {
      padding-left: 14px;
    }

    .node-btn {
      display: flex;
      align-items: center;
      gap: 4px;
      padding: 4px 8px;
      font-size: 0.8125rem;
      color: var(--color-muted);
      background: transparent;
      border: 1px solid transparent;
      border-radius: 6px;
      cursor: pointer;
      text-align: left;
      transition: all 150ms ease;
      user-select: none;
    }

    .node-btn:hover {
      color: var(--color-foreground);
      background: var(--color-primary);
    }

    .node-btn:focus-visible {
      outline: 2px solid var(--color-accent);
      outline-offset: 1px;
    }

    .node-btn.selected {
      color: var(--color-foreground);
      background: var(--color-accent);
      border-color: var(--color-accent);
    }

    .chevron {
      font-size: 16px;
      transform: rotate(-90deg);
      transition: transform 150ms ease;
      color: var(--color-accent);
    }

    .chevron.chevron-open {
      transform: rotate(0);
    }

    .leaf-dot {
      width: 4px;
      height: 4px;
      margin: 0 6px;
      border-radius: 50%;
      background: currentColor;
      opacity: 0.6;
      flex-shrink: 0;
    }

    .no-articles {
      padding: 2px 8px 2px 28px;
      font-size: 0.75rem;
      font-style: italic;
      color: var(--color-muted);
      opacity: 0.7;
    }
  `],
})
export class DateDrilldownComponent {
  private readonly state = inject(SearchStateService);
  private static readonly monthFormat = new Intl.DateTimeFormat('en-US', { month: 'short' });

  // ── Selection (read from the shared state) ──────────────────────────────────
  readonly selectedYear = computed(() => this.state.year);
  readonly selectedMonth = computed(() => this.state.month);
  readonly selectedDay = computed(() => this.state.day);

  // ── Facets of the last response ─────────────────────────────────────────────
  // Falls back to the selected year when the response facets are empty: a
  // 0-result search (e.g. year + a keyword that matches nothing) still lets
  // the user see — and re-click to deselect — the active year.
  readonly years = computed<number[]>(() => {
    const facet = this.state.results?.facets.years ?? [];
    if (facet.length > 0) return facet;
    const y = this.state.year;
    return y === null ? [] : [y];
  });
  readonly months = computed<number[]>(() => this.state.results?.facets.months ?? []);
  readonly days = computed<number[]>(() => this.state.results?.facets.days ?? []);

  readonly visible = computed(() => this.years().length > 0);

  /** Roving-tabindex anchor: index in the flat visible node list. */
  private readonly activeIndex = signal(0);

  // ── Labels & expansion state ────────────────────────────────────────────────
  monthLabel(month: number): string {
    return DateDrilldownComponent.monthFormat.format(new Date(2000, month - 1, 1));
  }

  yearExpanded(year: number): boolean {
    const selected = this.selectedYear();
    return selected !== null && selected === year;
  }

  monthExpanded(month: number): boolean {
    const m = this.selectedMonth();
    return m !== null && m === month && this.selectedYear() !== null;
  }

  private isExpanded(node: DateNode): boolean {
    switch (node.level) {
      case 1: return this.yearExpanded(node.value);
      case 2: return this.monthExpanded(node.value);
      default: return false; // days are leaves
    }
  }

  // ── Selection actions (write the state; the page's effect re-fires search) ──
  selectYear(year: number): void {
    this.state.setYear(year === this.state.year ? null : year);
    this.focusAnchor(1, year);
  }

  selectMonth(month: number): void {
    // The year is always active while a month row is visible; only toggle month.
    this.state.setMonth(month === this.state.month ? null : month);
    this.focusAnchor(2, month);
  }

  selectDay(day: number): void {
    this.state.setDay(day === this.state.day ? null : day);
    this.focusAnchor(3, day);
  }

  // ── Keyboard navigation (tree pattern: ↑/↓ move, → expand/in, ← collapse/out)
  onKeydown(event: KeyboardEvent): void {
    const buttons = Array.from(
      (event.currentTarget as HTMLElement).querySelectorAll<HTMLButtonElement>('button[role="treeitem"]')
    );
    if (buttons.length === 0) return;

    const items = this.flatItems();
    const current = buttons.indexOf(document.activeElement as HTMLButtonElement);
    const move = (index: number): void => {
      const clamped = Math.max(0, Math.min(buttons.length - 1, index));
      this.activeIndex.set(clamped);
      buttons[clamped]?.focus();
    };

    switch (event.key) {
      case 'ArrowDown':
        move(current + 1);
        break;
      case 'ArrowUp':
        move(current - 1);
        break;
      case 'Home':
        move(0);
        break;
      case 'End':
        move(buttons.length - 1);
        break;
      case 'ArrowRight': {
        if (current < 0) break;
        const node = items[current];
        if (node && !this.isExpanded(node)) {
          // expand = activate
          this.activate(node);
        } else {
          move(current + 1); // expanded → first child
        }
        break;
      }
      case 'ArrowLeft': {
        if (current < 0) break;
        const node = items[current];
        if (node && this.isExpanded(node)) {
          // collapse = deactivate (keeps the other levels, cascades children)
          this.activate(node);
        } else {
          // move to the nearest ancestor
          for (let i = current - 1; i >= 0; i--) {
            if (items[i].level < node.level) {
              move(i);
              break;
            }
          }
        }
        break;
      }
      default:
        return;
    }
    event.preventDefault();
  }

  /** (focus) keeps the roving anchor on the node the user focused/activated. */
  focusAnchor(level: 1 | 2 | 3, value: number): void {
    const items = this.flatItems();
    const idx = items.findIndex(n => n.level === level && n.value === value);
    if (idx >= 0) this.activeIndex.set(idx);
  }

  /** tabindex for a rendered node: 0 for the roving anchor, -1 otherwise. */
  tabIndex(level: 1 | 2 | 3, value: number): number {
    const items = this.flatItems();
    const idx = items.findIndex(n => n.level === level && n.value === value);
    return idx >= 0 && idx === this.activeIndex() ? 0 : -1;
  }

  private activate(node: DateNode): void {
    switch (node.level) {
      case 1: this.selectYear(node.value); break;
      case 2: this.selectMonth(node.value); break;
      case 3: this.selectDay(node.value); break;
    }
  }

  /** Flat, DOM-order list of the visible nodes (for keyboard nav + roving tabindex). */
  private flatItems(): DateNode[] {
    const items: DateNode[] = [];
    for (const year of this.years()) {
      items.push({ level: 1, value: year });
      if (this.yearExpanded(year)) {
        for (const month of this.months()) {
          items.push({ level: 2, value: month });
          if (this.monthExpanded(month)) {
            for (const day of this.days()) {
              items.push({ level: 3, value: day });
            }
          }
        }
      }
    }
    return items;
  }
}
