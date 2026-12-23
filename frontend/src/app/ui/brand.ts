import { Component, effect, ElementRef, inject, input } from '@angular/core';

/**
 * The Verity mark: a V drawn as a tick, always in these colours, on the deep green field. While busy it is written stroke by stroke, over and over.
 * When the work ends it finishes the stroke it is on, so what stays is the logo itself.
 * index.html (before any script), favicon.svg and the README banner need their own copy of the two shapes. brand.spec.ts keeps them the same.
 */
@Component({
  selector: 'app-mark',
  host: { class: 'mark', 'aria-hidden': 'true' },
  template: `<svg viewBox="0 0 24 24">
    @for (layer of busy() ? ['ghost', 'pen'] : ['pen']; track layer) {
      <g [class]="layer"><path d="M2.46 8.34L5.54 6.66l4.63 8.51-.34 6.66z" fill="currentColor" /><path d="M10.17 15.17L18.56 3l2.88 2L9.83 21.83z" class="fill-marker" /></g>
    }</svg>`,
})
export class Mark {
  readonly busy = input(false);

  constructor() {
    const host: HTMLElement = inject(ElementRef).nativeElement;
    effect(() => {
      const strokes = this.busy() ? [] : [...host.querySelectorAll('.pen > *')].map((stroke) => ({ stroke, from: getComputedStyle(stroke).clipPath }));
      host.classList.toggle('drawing', this.busy());
      // Ending a CSS animation jumps, so the last bit is drawn from wherever it was.
      for (const { stroke, from } of strokes) {
        if (/^inset\(.*%/.test(from)) stroke.animate([{ clipPath: from }, { clipPath: 'inset(0)' }], { duration: 260, easing: 'cubic-bezier(0.23, 1, 0.32, 1)' });
      }
    });
  }
}

/** The whole logo, for the header. It is drawn again while the next page loads, if that takes long enough to notice. */
@Component({
  selector: 'app-brand',
  imports: [Mark],
  host: { class: 'wordmark flex items-center gap-2 text-lg' },
  template: `<app-mark class="size-6" [busy]="busy()" />Verity`,
})
export class Brand {
  readonly busy = input(false);
}
