import { Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { StatusChip } from '../ingest/status-chip';
import { Icon, IconName } from '../ui/icon';
import { between, Entry, said, whoDid } from './activity-api';
import { When } from './when';

const MARKS: Record<string, [icon: IconName, tone: string]> = {
  completed: ['valid', 'text-teal'], running: ['busy', 'text-ink'], failed: ['alert', 'text-red'], blocked: ['alert', 'text-red'], interrupted: ['clock', 'text-muted'], cancelled: ['none', 'text-muted'],
};

/** What happened, newest first. */
@Component({
  selector: 'app-timeline',
  imports: [Icon, RouterLink, StatusChip, When],
  template: `
    <ol class="divide-y divide-line border-y border-line" [attr.aria-label]="label()">
      @for (e of entries(); track e.key) {
        <li class="log-row">
          <app-icon [name]="mark(e)[0]" class="mt-0.5 size-5! {{ mark(e)[1] }}" />
          <div class="min-w-0">
            <p class="flex flex-wrap items-baseline gap-x-3"><span class="font-semibold">{{ said(e) }}</span>@if (e.status !== 'completed') { <app-status-chip [icon]="false" [value]="e.status" /> }</p>
            @if (e.detail?.subject && links() !== 'none') { <p class="text-muted wrap-anywhere"><a class="link font-normal" [routerLink]="['/activity/emails', e.emailId]">{{ e.detail?.subject }}</a></p> }
            @if (e.message) { <p class="max-w-[75ch] text-muted wrap-anywhere">{{ e.message }}</p> }
          </div>
          <p class="log-about"><span>{{ who(e) }}</span>
            @if (links() === 'all') { <a class="link font-mono font-medium" [routerLink]="['/activity/batches', e.batchId]"><span class="sr-only">Batch </span>{{ e.batchId.slice(0, 8) }}</a> }</p>
          <p class="log-when"><app-when [at]="e.at" [seconds]="true" />@if (e.startedAt && e.status !== 'running') { <span>Took {{ between(e.startedAt, e.at) }}</span> }</p>
        </li>
      }
    </ol>`,
})
export class Timeline {
  readonly entries = input.required<Entry[]>();
  readonly label = input('What happened, newest first');
  /** What an entry leads to: its batch and email, only its email, or nothing because this page is already about it. */
  readonly links = input<'all' | 'emails' | 'none'>('all');
  protected readonly said = said;
  protected readonly who = whoDid;
  protected readonly between = between;
  protected mark = (e: Entry) => MARKS[e.status] ?? MARKS['cancelled'];
}
