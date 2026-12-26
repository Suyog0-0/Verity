import { Component, computed, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { messageFrom } from '../ingest/batch-api';
import { Gate } from '../ingest/gate';
import { StatusChip } from '../ingest/status-chip';
import { Icon, IconName } from '../ui/icon';
import { ActivityApi, ago, BatchActivity, between, EMAIL_STATUSES, EntryPage, keepReading, lasted, LATER, merged, SOON, Stage, stageOf, STAGES, WORKERS } from './activity-api';
import { Timeline } from './timeline';
import { When, zone } from './when';

/** The colour of the field is whose turn it is, as on the batch's own page. */
const TURN: Record<string, string> = { waiting_person: 'is-you', failed: 'is-stopped', blocked: 'is-stopped', cancelled: 'is-closed', on_hold: 'is-closed', completed: 'is-done' };
const MARKS: Record<string, [icon: IconName, tone: string]> = {
  completed: ['valid', 'text-teal'], running: ['busy', 'text-ink'], failed: ['alert', 'text-red'], blocked: ['alert', 'text-red'], waiting_person: ['clock', 'text-ink'],
  waiting_worker: ['clock', 'text-ink'], retry_scheduled: ['clock', 'text-ink'], on_hold: ['lock', 'text-ink'],
};
const QUIET = ['pending', 'not_needed', 'not_reached'];

@Component({
  imports: [Gate, Icon, RouterLink, StatusChip, Timeline, When],
  templateUrl: './batch-activity-page.html',
})
export class BatchActivityPage implements OnInit {
  private readonly api = inject(ActivityApi);
  private readonly gone = inject(DestroyRef);
  readonly id = input.required<string>(); // from the route
  protected readonly data = signal<BatchActivity | null>(null);
  protected readonly log = signal<EntryPage | null>(null);
  protected readonly error = signal('');
  protected readonly older = signal(false);
  protected again: () => Promise<void> = async () => {};

  protected readonly zone = zone;
  protected readonly labels = STAGES;
  protected readonly ago = ago;
  protected readonly lasted = lasted;
  protected readonly between = between;
  protected readonly turn = computed(() => TURN[this.data()?.now.state ?? ''] ?? '');
  protected readonly quiet = (s: Stage) => QUIET.includes(s.state);
  protected readonly mark = (s: Stage) => MARKS[s.state] ?? (['empty', 'text-edge'] as const);
  /** Neighbouring stages that the same one does, so who does what is said once. */
  protected readonly parts = computed(() => this.data()?.stages.reduce<{ who: string; stages: Stage[] }[]>((parts, stage) => {
    const who = stage.worker ? WORKERS[stage.worker] : 'You';
    if (parts.at(-1)?.who === who) parts.at(-1)!.stages.push(stage);
    else parts.push({ who, stages: [stage] });
    return parts;
  }, []) ?? []);
  protected readonly mails = computed(() => EMAIL_STATUSES.filter((s) => this.data()?.emails[s]).map((s) => ({ status: s, count: this.data()!.emails[s] })));

  protected readonly title = computed(() => {
    const now = this.data()!.now;
    switch (now.state) {
      case 'running': return stageOf(now.stage);
      case 'waiting_worker': return `Waiting for the ${WORKERS[now.worker!].toLowerCase()}`;
      case 'retry_scheduled': return `The ${WORKERS[now.worker!].toLowerCase()} will try again`;
      case 'waiting_person': return { questions: 'Waiting for your answers', approve: 'Waiting for you to approve the plan', approve_output: 'Waiting for you to approve the cleaned result', review: 'Waiting for your review' }[now.stage] ?? 'Waiting for your files';
      case 'on_hold': return 'On hold';
      case 'completed': return 'Loaded and complete';
      case 'cancelled': return now.stage === 'review' || now.stage === 'approve_output' ? 'You rejected this result' : now.stage === 'approve' ? 'You rejected this plan' : 'Nothing more will happen';
      case 'failed': return now.stage === 'load' ? 'Loading failed' : 'Preparation failed';
      default: return 'Preparation stopped';
    }
  });
  /** What a person can do about it, and what it holds up. */
  protected readonly why = computed(() => {
    const now = this.data()!.now;
    switch (now.state) {
      case 'running': return '';
      case 'waiting_worker': return `${now.message ?? 'The batch is safe in the queue.'} It goes on by itself once that worker is connected.`;
      case 'retry_scheduled': return `${now.message ?? ''} You don’t need to do anything.`.trim();
      case 'waiting_person': return { questions: 'Nothing is cleaned until the questions are answered and you approve the plan.', approve: 'Nothing is cleaned until you approve the plan.', approve_output: 'The files are cleaned. The final checks don’t start until you approve that result.', review: 'Nothing is loaded until you approve the result.' }[now.stage] ?? 'The workers start after you finish the batch.';
      case 'on_hold': return `${now.message ?? ''} It can’t be changed, finished, prepared or loaded until an administrator removes the hold.`.trim();
      case 'completed': return 'Its approved rows are in your data.';
      case 'failed': case 'blocked': return `${now.message ?? ''} ${now.stage === 'load' ? 'Open the batch to try the load again.' : 'Nothing after it was started. To try again, open the batch, choose Revise batch and finish it again.'}`.trim();
      default: return now.message ?? 'Open the batch and choose Revise batch to start again with other files.';
    }
  });
  /** The name the five strokes know this moment by. */
  protected readonly gate = computed(() => {
    const { stage, state } = this.data()!.now;
    return state === 'completed' ? 'loaded' : state === 'on_hold' ? 'on_hold' : stage === 'files' ? 'collecting' : stage === 'questions' ? 'awaiting_answers' : stage === 'approve' ? (state === 'cancelled' ? 'plan_rejected' : 'awaiting_approval') : stage === 'approve_output' ? (state === 'cancelled' ? 'output_rejected' : 'awaiting_output_review') : stage === 'review' ? (state === 'cancelled' ? 'result_rejected' : 'ready_for_review')
      : stage === 'load' ? (state === 'failed' ? 'load_failed' : 'loading') : state === 'failed' || state === 'blocked' ? 'failed' : 'ready_for_processing';
  });

  ngOnInit() {
    this.again = keepReading(() => this.read(), () => (['running', 'retry_scheduled'].includes(this.data()?.now.state ?? '') ? SOON : LATER), this.gone);
  }

  private async read() {
    try {
      const data = await this.api.batch(this.id(), this.gone);
      this.data.set(data);
      this.log.update((shown) => merged(shown, data.history));
      this.error.set('');
    } catch (e) {
      this.error.set(messageFrom(e));
    }
  }

  protected async more() {
    this.older.set(true);
    try {
      const page = await this.api.list({ batch: this.id(), before: this.log()!.next! }, this.gone);
      this.log.update((shown) => ({ entries: [...shown!.entries, ...page.entries], next: page.next }));
    } catch (e) {
      this.error.set(messageFrom(e));
    }
    this.older.set(false);
  }
}
