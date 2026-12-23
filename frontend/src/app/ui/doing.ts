import { Component, input } from '@angular/core';
import { Icon } from './icon';

/** The label of a button, and what it says while it works. Both keep their place, so the button never changes size. */
@Component({
  selector: 'app-doing',
  imports: [Icon],
  host: { class: 'grid place-items-center *:col-start-1 *:row-start-1 *:inline-flex *:items-center *:gap-2' },
  template: `<span [class.invisible]="busy()"><ng-content /></span>
    <span [class.invisible]="!busy()"><app-icon [name]="busy() ? 'busy' : 'empty'" />{{ now() }}</span>`,
})
export class Doing {
  readonly busy = input.required<boolean>();
  readonly now = input.required<string>();
}
