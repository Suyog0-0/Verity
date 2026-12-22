import { Component } from '@angular/core';

/** The V of Verity, drawn as a tick. */
@Component({
  selector: 'app-mark',
  host: { 'aria-hidden': 'true', class: 'inline-block shrink-0' },
  template: `<svg viewBox="0 0 24 24" class="size-full">
    <path d="M2.46 8.34L5.54 6.66l4.63 8.51-.34 6.66z" fill="currentColor" /><path d="M10.17 15.17L18.56 3l2.88 2L9.83 21.83z" class="mark-tick" /></svg>`,
})
export class Mark {}
