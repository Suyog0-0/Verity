import { Component, computed, DestroyRef, ElementRef, inject, input, OnInit, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { messageFrom } from '../ingest/batch-api';
import { Dialog } from '../ui/dialog';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { ActivityApi, EMAIL_TYPES, EmailDetail, keepReading, LATER, SOON } from './activity-api';
import { Timeline } from './timeline';
import { When, zone } from './when';

const TITLES = { queued: 'Waiting to be sent', sending: 'Being sent now', retry: 'Verity will try again', sent: 'Accepted by the mail server', failed: 'This email couldn’t be sent' };
const KINDS: Record<string, string> = {
  temporary: 'Probably for now: the same email can get through later.', permanent: 'For good: sending the same email again can’t work.',
  needs_fix: 'Until someone corrects the mail settings of the email worker.', unknown: 'Not known.',
};

@Component({
  imports: [Dialog, Doing, Icon, RouterLink, Timeline, When],
  templateUrl: './email-page.html',
})
export class EmailPageView implements OnInit {
  private readonly api = inject(ActivityApi);
  private readonly gone = inject(DestroyRef);
  readonly id = input.required<string>(); // from the route
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  protected readonly detail = signal<EmailDetail | null>(null);
  protected readonly error = signal('');
  protected readonly sending = signal(false);
  protected readonly refused = signal('');
  protected again: () => Promise<void> = async () => {};

  protected readonly zone = zone;
  protected readonly titles = TITLES;
  protected readonly kinds = KINDS;
  protected readonly typeOf = (type: string) => EMAIL_TYPES[type] ?? type.replaceAll('_', ' ');
  protected readonly about = computed(() => {
    const e = this.detail()!.email;
    switch (e.status) {
      case 'queued': return 'It’s safe in the queue and goes out once the email worker is connected.';
      case 'sending': return 'The email worker is talking to the mail server.';
      case 'retry': return `${e.problem ?? 'The last attempt was cut off.'} The email worker tries again by itself.`;
      case 'sent': return 'That isn’t proof of delivery: the mail server doesn’t report back whether it reached the inbox.';
      default: return e.problem ?? '';
    }
  });

  ngOnInit() {
    this.again = keepReading(() => this.read(), () => (this.detail()?.email.status === 'sending' ? SOON : LATER), this.gone);
  }

  private async read() {
    try {
      this.detail.set(await this.api.email(this.id(), this.gone));
      this.error.set('');
    } catch (e) {
      this.error.set(messageFrom(e));
    }
  }

  protected async sendAgain() {
    if (this.sending()) return;
    this.sending.set(true);
    this.refused.set('');
    try {
      await this.api.sendAgain(this.id());
    } catch (e) {
      this.refused.set(messageFrom(e));
    }
    await this.read(); // also after a refusal: someone else may have done it already
    this.sending.set(false);
    this.heading()?.nativeElement.focus(); // the button is gone, and this says what happened
  }
}
