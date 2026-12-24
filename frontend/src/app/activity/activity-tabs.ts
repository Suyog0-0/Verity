import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

@Component({
  selector: 'app-activity-tabs',
  imports: [RouterLink],
  template: `<nav aria-label="Activity" class="border-b-2 border-ink"><ul class="tabs">
    <li><a class="tab" routerLink="/activity" [attr.aria-current]="at() === 'activity' ? 'page' : null">Batches and workers</a></li>
    <li><a class="tab" routerLink="/activity/emails" [attr.aria-current]="at() === 'emails' ? 'page' : null">Emails</a></li>
  </ul></nav>`,
})
export class ActivityTabs {
  readonly at = input.required<'activity' | 'emails'>();
}
