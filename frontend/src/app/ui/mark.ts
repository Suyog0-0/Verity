import { Component } from '@angular/core';

/** The V of Verity, drawn as a tick. */
@Component({
  selector: 'app-mark',
  host: { 'aria-hidden': 'true', class: 'inline-block shrink-0' },
  template: `<svg viewBox="0 0 24 24" class="size-full" fill="none" stroke-width="3.5" stroke-linecap="square">
    <path d="M4 7.5l6 11" stroke="currentColor" /><path d="M10 18.5L20 4" class="stroke-teal-bright" /></svg>`,
})
export class Mark {}
