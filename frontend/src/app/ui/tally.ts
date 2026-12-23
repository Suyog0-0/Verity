import { Component, computed, input } from '@angular/core';

/**
 * Every row, drawn: clean rows stand in line, rows set aside drop out of it, removed copies are cut short.
 * A picture of numbers that are also written beside it, so screen readers skip it.
 */
@Component({
  selector: 'app-tally',
  host: { class: 'block', 'aria-hidden': 'true', '[style.--lines]': 'lines()' },
  template: `<svg class="tally size-full" preserveAspectRatio="none" [attr.viewBox]="'0.33 0 ' + (columns() - 0.66) + ' ' + lines()">
    @for (p of paths(); track p.kind) { <path [attr.class]="p.kind" [attr.d]="p.d" /> }</svg>`,
})
export class Tally {
  readonly clean = input.required<number>();
  readonly aside = input.required<number>();
  readonly copies = input.required<number>();
  readonly columns = input(100);
  /** How many rows one mark stands for. The same for every tally that is compared. */
  readonly each = input(1);
  private readonly counts = computed(() => {
    const each = this.each();
    return { clean: marksFor(this.clean(), each), aside: marksFor(this.aside(), each), copy: marksFor(this.copies(), each) };
  });
  protected readonly lines = computed(() => Math.max(1, Math.ceil(Object.values(this.counts()).reduce((a, b) => a + b) / this.columns())));
  protected readonly paths = computed(() => {
    const draw = { clean: (x: number, y: number) => `M${x + 0.5} ${y + 0.04}v.66`, aside: (x: number, y: number) => `M${x + 0.5} ${y + 0.3}v.66`, copy: (x: number, y: number) => `M${x + 0.5} ${y + 0.4}v.3` };
    let i = 0;
    return (['clean', 'aside', 'copy'] as const).map((kind) => ({ kind, d: Array.from({ length: this.counts()[kind] }, () => draw[kind](i % this.columns(), Math.floor(i++ / this.columns()))).join('') }));
  });
}

/** How many marks a number of rows gets. Never none, because the few exceptions are what the picture is for. */
export const marksFor = (rows: number, each: number) => rows && Math.max(1, Math.round(rows / each));

/** A round number of rows for one mark, so that any number of rows takes at most about this many marks. */
export function rowsPerMark(rows: number, most = 500): number {
  for (let power = 1; ; power *= 10) for (const step of [1, 2, 4, 5]) if (rows / (step * power) <= most) return step * power;
}
