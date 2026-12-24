import { DatePipe } from '@angular/common';
import { Component, input } from '@angular/core';

/** A recorded time in the reader's own time zone. The record itself is in UTC, which shows on pointing at it. */
@Component({
  selector: 'app-when',
  imports: [DatePipe],
  template: `<time [attr.datetime]="at()" [title]="(at() | date: 'd MMM y, HH:mm:ss' : 'UTC') + ' UTC'">{{ at() | date: (seconds() ? 'd MMM y, HH:mm:ss' : 'd MMM y, HH:mm') }}</time>`,
})
export class When {
  readonly at = input.required<string>();
  readonly seconds = input(false);
}
/** "GMT+5:45", to say once per page which zone that is. */
export const zone = new Intl.DateTimeFormat('en', { timeZoneName: 'shortOffset' }).formatToParts().find((p) => p.type === 'timeZoneName')?.value ?? 'your time zone';
