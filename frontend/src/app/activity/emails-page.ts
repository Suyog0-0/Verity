import { Location } from '@angular/common';
import { HttpParams } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { messageFrom } from '../ingest/batch-api';
import { StatusChip } from '../ingest/status-chip';
import { Icon } from '../ui/icon';
import { ActivityApi, EMAIL_STATUSES, EMAIL_TYPES, EmailPage, EmailStatus, filled, keepReading, LATER, SOON } from './activity-api';
import { ActivityTabs } from './activity-tabs';
import { When, zone } from './when';

const FILTERS = ['search', 'status', 'type', 'batch', 'sort', 'page'] as const;
type Filters = Record<(typeof FILTERS)[number], string>;
const NONE: Filters = { search: '', status: '', type: '', batch: '', sort: '', page: '' };
const TYPING_MS = 300;

@Component({
  imports: [ActivityTabs, Icon, RouterLink, StatusChip, When],
  templateUrl: './emails-page.html',
})
export class EmailsPage implements OnInit {
  private readonly api = inject(ActivityApi);
  private readonly gone = inject(DestroyRef);
  private readonly location = inject(Location);
  // From the address, so that a filtered list survives a reload and the way back.
  readonly search = input<string>();
  readonly status = input<string>();
  readonly type = input<string>();
  readonly batch = input<string>();
  readonly sort = input<string>();
  readonly page = input<string>();
  protected readonly filters = signal<Filters>(NONE);
  protected readonly filtered = computed(() => { const { sort, page, ...rest } = this.filters(); return Object.values(rest).some(Boolean); });
  protected readonly list = signal<EmailPage | null>(null);
  protected readonly error = signal('');
  protected readonly loading = signal(false);
  protected again: () => Promise<void> = async () => {};
  private typing?: ReturnType<typeof setTimeout>;

  protected readonly zone = zone;
  protected readonly statuses = EMAIL_STATUSES;
  protected readonly types = Object.entries(EMAIL_TYPES);
  protected readonly typeOf = (type: string) => EMAIL_TYPES[type] ?? type.replaceAll('_', ' ');
  protected readonly all = computed(() => EMAIL_STATUSES.reduce((sum, s) => sum + this.count(s), 0));
  protected readonly pages = computed(() => Math.max(1, Math.ceil((this.list()?.total ?? 0) / (this.list()?.pageSize ?? 1))));
  protected readonly headline = computed(() => {
    const [failed, waiting] = [this.count('failed'), this.count('queued') + this.count('retry')];
    const emails = (n: number) => `${n} ${n === 1 ? 'email' : 'emails'}`;
    return !this.list() ? 'Emails' : failed ? `${emails(failed)} couldn’t be sent` : waiting ? `${emails(waiting)} waiting` : this.all() ? 'Every email was accepted' : 'No emails yet';
  });

  constructor() { this.gone.onDestroy(() => clearTimeout(this.typing)); }
  ngOnInit() {
    this.filters.set(Object.fromEntries(FILTERS.map((f) => [f, this[f]() ?? ''])) as Filters);
    this.again = keepReading(() => this.read(), () => (this.count('sending') ? SOON : LATER), this.gone);
  }

  protected count(status: EmailStatus) { return this.list()?.counts[status] ?? 0; }

  private async read() {
    const asked = this.filters();
    try {
      const list = await this.api.emails(asked, this.gone);
      if (asked !== this.filters()) return; // the filters changed while this was on its way
      this.list.set(list);
      this.error.set('');
    } catch (e) {
      if (asked === this.filters()) this.error.set(messageFrom(e));
    }
    this.loading.set(false);
  }

  /** Another filter starts at the first page again. */
  protected set(values: Partial<Filters>) {
    this.filters.update((f) => ({ ...f, page: '', ...values }));
    this.loading.set(true);
    this.location.replaceState('/activity/emails', new HttpParams({ fromObject: filled(this.filters()) }).toString());
    void this.read();
  }
  protected typed(search: string) {
    clearTimeout(this.typing);
    this.typing = setTimeout(() => this.set({ search }), TYPING_MS);
  }
  protected turn(page: number, top: HTMLElement) {
    this.set({ page: `${page}` });
    top.scrollIntoView();
  }
  protected clear() { this.set({ ...NONE, sort: this.filters().sort }); }
}
