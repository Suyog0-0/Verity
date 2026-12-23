import { Component } from '@angular/core';

/**
 * The Verity logo: the V drawn as a tick, then the name. Always this size and these colours, on the deep green header.
 * index.html (before any script), favicon.svg and the README banner need their own copy of the two shapes. brand.spec.ts keeps them the same.
 */
@Component({
  selector: 'app-brand',
  host: { class: 'wordmark flex items-center gap-2 text-lg' },
  template: `<svg viewBox="0 0 24 24" class="size-6 shrink-0" aria-hidden="true"><path d="M2.46 8.34L5.54 6.66l4.63 8.51-.34 6.66z" fill="currentColor" /><path d="M10.17 15.17L18.56 3l2.88 2L9.83 21.83z" class="fill-marker" /></svg>Verity`,
})
export class Brand {}
