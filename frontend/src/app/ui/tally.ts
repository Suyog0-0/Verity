import { Component, computed, input } from '@angular/core';

/**
 * Every row, drawn: clean rows are upright marks, rows set aside are struck, removed copies are cut short.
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
  /** The exceptions are rounded first and never to nothing, because they are what the picture is for. */
  private readonly counts = computed(() => {
    const marks = (rows: number) => rows && Math.max(1, Math.round(rows / this.each()));
    return { clean: marks(this.clean()), aside: marks(this.aside()), copy: marks(this.copies()) };
  });
  protected readonly lines = computed(() => Math.max(1, Math.ceil(Object.values(this.counts()).reduce((a, b) => a + b) / this.columns())));
  protected readonly paths = computed(() => {
    const draw = { clean: (x: number, y: number) => `M${x + 0.5} ${y + 0.12}v.76`, aside: (x: number, y: number) => `M${x + 0.05} ${y + 0.88}h.34l.56-.76h-.34z`, copy: (x: number, y: number) => `M${x + 0.5} ${y + 0.55}v.33` };
    let i = 0;
    return (['clean', 'aside', 'copy'] as const).map((kind) => ({ kind, d: Array.from({ length: this.counts()[kind] }, () => draw[kind](i % this.columns(), Math.floor(i++ / this.columns()))).join('') }));
  });
}

/** A round number of rows for one mark, so that a batch of any size takes at most about 500 marks. */
export function rowsPerMark(rows: number): number {
  for (let power = 1; ; power *= 10) for (const step of [1, 2, 4, 5]) if (rows / (step * power) <= 500) return step * power;
}
