import { Component, computed, DestroyRef, effect, inject, input, OnInit, output, signal } from '@angular/core';
import { Icon, IconName } from '../ui/icon';
import { BatchApi, messageFrom, num, OUTDATED, Preparation } from './batch-api';
import { PlanPanel } from './plan-panel';
import { Review, ReviewApi } from './review-api';
import { ReviewPanel } from './review-panel';
import { StatusChip } from './status-chip';

const REFRESH_MS = 4000;
const FINAL = ['ready_for_review', 'failed', 'blocked', 'superseded', 'plan_rejected', 'output_rejected'];
/** What the page around this says while it's a person's turn. */
export const YOURS: Record<string, string> = {
  awaiting_answers: 'Verity read your files and found something that only you can explain. Nothing is cleaned until you’ve approved a plan.',
  awaiting_approval: 'Read what Verity would do. Nothing is cleaned until you approve it.',
  awaiting_output_review: 'Your files are cleaned. Look at what came out: the final checks don’t start until you approve it.',
};
/** What a person needs to know about each stage, and the run statuses that belong to it. */
const STAGES = [
  { label: 'Check the files haven’t changed', statuses: ['verifying_inputs'] },
  { label: 'Measure the data and find problems', statuses: ['profiling'] },
  { label: 'Answer what only you can know', statuses: ['awaiting_answers'] },
  { label: 'Write the cleaning plan', statuses: ['generating_rules', 'plan_frozen'] },
  { label: 'Approve the plan', statuses: ['awaiting_approval', 'plan_rejected'] },
  { label: 'Clean a copy in an isolated sandbox', statuses: ['checking_approval', 'executing'] },
  { label: 'Approve the cleaned result', statuses: ['awaiting_output_review', 'output_rejected'] },
  { label: 'Check every row of the result', statuses: ['checking_output', 'validating_outputs', 'repairing'] },
  { label: 'Save the result for review', statuses: ['storing'] },
];
const [ASK, PLAN, APPROVE, CLEAN, APPROVE_OUTPUT, CHECK] = [2, 3, 4, 5, 6, 7];
type Mark = 'done' | 'now' | 'you' | 'stopped' | 'later';
const MARKS: Record<Mark, [icon: IconName, tone: string, word: string]> = {
  done: ['valid', 'text-teal', 'Done'], now: ['busy', 'text-ink', 'In progress'], you: ['clock', 'text-ink', 'Your turn'], stopped: ['alert', 'text-red', 'Stopped here'], later: ['empty', 'text-edge', 'Not started'],
};

/** What was already asked for, or null where that failed. */
export interface Ahead { run: Promise<Preparation | null>; review: Promise<Review | null> }

/** Shows only what the database recorded. There is no percentage, because nobody knows one. */
@Component({
  selector: 'app-preparation',
  imports: [Icon, PlanPanel, ReviewPanel, StatusChip],
  templateUrl: './preparation-panel.html',
})
export class PreparationPanel implements OnInit {
  private readonly api = inject(BatchApi);
  private readonly reviews = inject(ReviewApi);
  private readonly gone = inject(DestroyRef);
  readonly batch = input.required<string>();
  readonly ahead = input<Ahead>();
  readonly loaded = output();
  /** The batch itself doesn't say how far it is, so this tells the page around it. */
  readonly stage = output<string>();
  /** Why it ended the way it did, in a sentence, or nothing. */
  readonly outcome = output<string>();
  /** Every reading of it, or null when there is none to show. */
  readonly known = output<Preparation | null>();
  protected readonly run = signal<Preparation | null>(null);
  protected readonly error = signal('');
  protected readonly marks = MARKS;
  protected readonly outdated = OUTDATED;
  private timer?: ReturnType<typeof setTimeout>;
  /** Asked for together with the preparation, because a finished one is followed by its review. */
  protected early?: Promise<Review | null>;

  protected readonly final = computed(() => FINAL.includes(this.run()?.status ?? ''));
  protected readonly chip = computed(() => { const s = this.run()!.status; return s === 'ready_for_review' ? 'prepared' : s === 'queued' || s in YOURS || this.final() ? s : 'running'; });
  protected readonly stages = computed(() => {
    const run = this.run()!;
    const queued = run.status === 'queued';
    const at = (status: string) => STAGES.findIndex((s) => s.statuses.includes(status));
    const current = queued ? (run.outputApproved ? CHECK : run.approved ? CLEAN : this.talked() ? PLAN : -1) : at(run.status) >= 0 ? at(run.status) : at(run.steps.at(-1)?.status ?? '');
    return STAGES.map(({ label, statuses }, i) => {
      const mark: Mark = run.status === 'ready_for_review' || i < current ? 'done' : i > current || queued ? 'later' : this.final() ? 'stopped' : run.status in YOURS ? 'you' : 'now';
      const facts = [...run.steps].reverse().find((s) => (i === ASK ? s.facts?.['questions'] : statuses.includes(s.status) && s.facts && !s.facts['questions']))?.facts;
      return { label, mark, note: mark === 'later' || !facts ? '' : this.note(facts) };
      // A person's stage that this batch didn't need isn't shown as done.
    }).filter(({ mark }, i) => mark !== 'done' || (i === ASK ? this.asked() : i === APPROVE ? run.approved : i !== APPROVE_OUTPUT || run.outputApproved));
  });
  /** Nothing about the questions or the plan is left to do, so they are part of the record. */
  protected readonly settled = computed(() => !!this.run()?.report || ['failed', 'blocked'].includes(this.run()?.status ?? ''));
  /** Once there is a result, or while it's the person's turn, how far Verity got is a detail. */
  protected readonly detail = computed(() => !!this.run()?.report || (this.run()?.status ?? '') in YOURS);
  private readonly asked = computed(() => this.run()!.steps.some((s) => s.facts?.['questions']));
  /** There were questions or a plan, so there is something to show about them. */
  protected readonly talked = computed(() => this.asked() || !!this.run()!.planVersion);
  protected readonly repairs = computed(() => this.run()!.steps.filter((s) => s.status === 'repairing').length);

  constructor() {
    this.gone.onDestroy(() => clearTimeout(this.timer));
    // With a result, the review knows more: it may already be decided or loaded.
    effect(() => { const run = this.run(); if (run && !run.report) { this.stage.emit(run.status); this.outcome.emit(YOURS[run.status] ?? run.outcomeMessage ?? ''); } });
  }

  ngOnInit() {
    this.early = this.ahead()?.review ?? this.reviews.get(this.batch(), this.gone).catch(() => null);
    void this.refresh();
  }

  /** Asks again only while something can still change, and only while the page is being looked at. */
  protected async refresh() {
    clearTimeout(this.timer);
    if (!document.hidden) {
      try {
        this.run.set((!this.run() && !this.error() && (await this.ahead()?.run)) || (await this.api.preparation(this.batch(), this.gone)));
        this.error.set('');
        this.known.emit(this.run());
      } catch (e) {
        this.error.set(messageFrom(e));
        if (!this.run()) { this.known.emit(null); return this.outcome.emit(''); }
      }
    }
    if (!this.final()) this.timer = setTimeout(() => void this.refresh(), REFRESH_MS);
  }

  private note(f: Record<string, number> & { model?: string }): string {
    const n = (value: number, word: string) => `${num(value)} ${word}${value === 1 ? '' : 's'}`;
    if ('problems' in f) return `${n(f['rows'], 'row')}, ${n(f['problems'], 'problem')} found`;
    // A repair adds rules, so the count comes from the plan in use and not from the stage that wrote the first one.
    if ('rules' in f) return `${n(this.run()!.rules?.length ?? f['rules'], 'rule')} frozen${this.run()!.planVersion ? ` in plan version ${this.run()!.planVersion}` : ''}${f.model ? `, with ideas from ${f.model}` : ', without AI'}${f['refused'] ? `. ${n(f['refused'], 'idea')} not used` : ''}`;
    if ('questions' in f) return n(f['questions'], 'question');
    if ('checks' in f) return f['failed'] ? `${f['failed']} of ${n(f['checks'], 'check')} failed` : `All ${n(f['checks'], 'check')} passed`;
    return '';
  }
}
