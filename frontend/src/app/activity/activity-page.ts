import { Location } from '@angular/common';
import { HttpParams } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AiAllowed } from '../ingest/ai-permission';
import { messageFrom } from '../ingest/batch-api';
import { StatusChip } from '../ingest/status-chip';
import { Icon } from '../ui/icon';
import { ActivityApi, ago, between, EMAIL_STATUSES, EntryPage, filled, keepReading, LATER, merged, Overview, SOON, stageOf, Task, WORKERS, WorkerState } from './activity-api';
import { ActivityTabs } from './activity-tabs';
import { Timeline } from './timeline';
import { When, zone } from './when';

/** What waits for a person, by stage. */
const YOURS: Record<string, string> = { questions: 'Verity has questions only you can answer', approve: 'The cleaning plan is waiting for your approval', approve_output: 'The cleaned result is waiting for your approval', review: 'The result is ready for you to review' };

/** What a worker's state means. None of them can say why a worker isn't there. */
const ABOUT: Record<WorkerState['state'], string> = {
  running: 'Working on a job now', idle: 'Connected and waiting for work', offline: 'Not connected now. Work waits until it is.', unknown: 'Has never reported here', unavailable: 'Its state couldn’t be read',
};
const NOBODY: WorkerState[] = (['prepare', 'load', 'email'] as const).map((name) => ({ name, state: 'unavailable', startedAt: null, seenAt: null }));
const FILTERS = ['batch', 'worker', 'type', 'status', 'from', 'to'] as const;
type Filters = Record<(typeof FILTERS)[number], string>;

@Component({
  imports: [ActivityTabs, AiAllowed, Icon, RouterLink, StatusChip, Timeline, When],
  templateUrl: './activity-page.html',
})
export class ActivityPage implements OnInit {
  private readonly api = inject(ActivityApi);
  private readonly gone = inject(DestroyRef);
  private readonly location = inject(Location);
  // From the address, so that a filtered list survives a reload and the way back.
  readonly batch = input<string>();
  readonly worker = input<string>();
  readonly type = input<string>();
  readonly status = input<string>();
  readonly from = input<string>();
  readonly to = input<string>();
  protected readonly filters = signal<Filters>({ batch: '', worker: '', type: '', status: '', from: '', to: '' });
  protected readonly filtered = computed(() => Object.values(this.filters()).some(Boolean));

  /** No day is in both, so asking would only find nothing. */
  protected readonly backwards = computed(() => { const { from, to } = this.filters(); return !!from && !!to && from > to; });

  protected readonly overview = signal<Overview | null>(null);
  protected readonly overviewError = signal('');
  protected readonly log = signal<EntryPage | null>(null);
  protected readonly logError = signal('');
  protected readonly older = signal(false);
  protected again: () => Promise<void> = async () => {};

  protected readonly zone = zone;
  protected readonly names = WORKERS;
  protected readonly about = ABOUT;
  protected readonly ago = ago;
  protected readonly between = between;
  protected readonly stageOf = stageOf;
  protected readonly emailStatuses = EMAIL_STATUSES;
  protected readonly types = Object.entries({
    batch_created: 'Batch created', upload_accepted: 'File accepted', upload_rejected: 'File rejected', batch_finished: 'Batch finished', batch_reopened: 'Batch reopened', batch_held: 'Batch put on hold', batch_released: 'Hold removed',
    prepare_started: 'Preparation started', prepare_stage: 'Preparation stages', prepare_finished: 'Preparation ended', review_approved: 'Result approved', review_rejected: 'Result rejected',
    load_requested: 'Load requested', load_finished: 'Loading ended', email_attempt: 'Attempts to send', email_requeued: 'Email sent again',
  });
  protected hasMail = (o: Overview) => EMAIL_STATUSES.some((s) => o.emails[s]);
  protected readonly workers = computed(() => this.overview()?.workers ?? NOBODY);
  private readonly count = (...states: string[]) => this.overview()?.tasks.filter((t) => states.includes(t.state)).length ?? 0;
  protected readonly headline = computed(() => {
    const running = this.count('running'), waiting = this.count('waiting_worker', 'retry_scheduled');
    const batches = (n: number) => `${n} ${n === 1 ? 'batch' : 'batches'}`;
    return !this.overview() ? 'Activity' : running ? `${batches(running)} in progress` : waiting ? `${batches(waiting)} waiting for a worker` : 'Nothing is running';
  });

  ngOnInit() {
    this.filters.set(Object.fromEntries(FILTERS.map((f) => [f, this[f]() ?? ''])) as Filters);
    this.again = keepReading(() => Promise.all([this.readOverview(), this.readLog()]), () => (this.count('running', 'retry_scheduled') ? SOON : LATER), this.gone);
  }

  private async readOverview() {
    try {
      this.overview.set(await this.api.overview(this.gone));
      this.overviewError.set('');
    } catch (e) {
      this.overviewError.set(messageFrom(e));
    }
  }

  /** The dates are days where the reader is. The API is asked for the moments those days begin and end. */
  private query() {
    const { from, to, batch, ...rest } = this.filters();
    const day = (value: string, add = 0) => { const d = new Date(`${value}T00:00`); d.setDate(d.getDate() + add); return d.toISOString(); };
    return { ...rest, batch, from: from && day(from), to: to && day(to, 1) };
  }

  private async readLog(before?: string) {
    if (this.backwards()) return;
    const asked = this.filters();
    try {
      const page = await this.api.list({ ...this.query(), before }, this.gone);
      if (asked !== this.filters()) return; // the filters changed while this was on its way
      this.log.update((shown) => (before && shown ? { entries: [...shown.entries, ...page.entries], next: page.next } : merged(shown, page)));
      this.logError.set('');
    } catch (e) {
      if (asked === this.filters()) this.logError.set(messageFrom(e));
    }
  }

  protected async more() {
    this.older.set(true);
    await this.readLog(this.log()!.next!);
    this.older.set(false);
  }

  protected set(name: keyof Filters, value: string) {
    this.filters.update((f) => ({ ...f, [name]: value }));
    this.show();
  }
  protected clear() {
    this.filters.set({ batch: '', worker: '', type: '', status: '', from: '', to: '' });
    this.show();
  }
  private show() {
    this.log.set(null);
    this.location.replaceState('/activity', new HttpParams({ fromObject: filled(this.filters()) }).toString(), this.location.getState());
    if (!this.backwards()) void this.readLog();
  }

  protected told(t: Task): string {
    return t.state === 'running' ? `${stageOf(t.stage)}, for ${between(t.since!)}`
      : t.state === 'retry_scheduled' ? `${WORKERS[t.worker!]}: attempt ${t.attempt} didn’t finish`
      : t.state === 'waiting_worker' ? `Waiting for the ${WORKERS[t.worker!].toLowerCase()}${t.since ? ` for ${between(t.since)}` : ''}`
      : t.state === 'waiting_person' ? YOURS[t.stage] : t.message ?? stageOf(t.stage);
  }
}
