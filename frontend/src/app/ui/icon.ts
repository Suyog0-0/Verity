import { Component, computed, input } from '@angular/core';

const RING = 'M10 2.75a7.25 7.25 0 1 0 0 14.5 7.25 7.25 0 0 0 0-14.5';
const EYE = 'M2.5 10S5 4.75 10 4.75 17.5 10 17.5 10 15 15.25 10 15.25 2.5 10 2.5 10M10 7.75a2.25 2.25 0 1 0 0 4.5 2.25 2.25 0 0 0 0-4.5';
const PATHS = {
  valid: `${RING}M6.75 10.25l2.25 2.25 4.25-4.75`,
  alert: `${RING}M10 6.25v4.5M10 13.5v.1`,
  clock: `${RING}M10 6.25V10l2.5 1.75`,
  empty: RING,
  none: `${RING}M7 10h6`,
  busy: 'M10 2.75a7.25 7.25 0 1 1-7.25 7.25',
  lock: 'M5.5 9h9a1 1 0 0 1 1 1v5.5a1 1 0 0 1-1 1h-9a1 1 0 0 1-1-1V10a1 1 0 0 1 1-1M7 9V6.5a3 3 0 0 1 6 0V9',
  upload: 'M10 13V4M6.5 7.25L10 3.75l3.5 3.5M3.5 13v2A1.5 1.5 0 0 0 5 16.5h10a1.5 1.5 0 0 0 1.5-1.5v-2',
  file: 'M5.5 2.75h6l3.5 3.5v10a1 1 0 0 1-1 1H5.5a1 1 0 0 1-1-1V3.75a1 1 0 0 1 1-1M11.5 2.75v3.5H15',
  copy: 'M8 7h7.25v9.25H8zM12 7V3.75H4.75V13H8',
  check: 'M4.5 10.5L8 14l7.5-8',
  eye: EYE,
  eyeOff: `${EYE}M3.75 3.75l12.5 12.5`,
  plus: 'M10 4.5v11M4.5 10h11',
  search: 'M9 3.75a5.25 5.25 0 1 0 0 10.5 5.25 5.25 0 0 0 0-10.5M12.9 12.9l3.6 3.6',
  next: 'M7.5 4.5L13 10l-5.5 5.5',
  back: 'M12.5 4.5L7 10l5.5 5.5',
};
export type IconName = keyof typeof PATHS;

/** One drawn set, one stroke weight. Always decorative: the word next to it carries the meaning. */
@Component({
  selector: 'app-icon',
  host: { 'aria-hidden': 'true' },
  template: `<svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round"
    class="size-full" [class.spin]="name() === 'busy'"><path [attr.d]="path()" /></svg>`,
})
export class Icon {
  readonly name = input.required<IconName>();
  protected readonly path = computed(() => PATHS[this.name()]);
}
