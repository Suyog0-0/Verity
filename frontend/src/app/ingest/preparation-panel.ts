import { Component, computed, DestroyRef, effect, inject, input, OnInit, output, signal } from '@angular/core';
import { Icon, IconName } from '../ui/icon';
import { BatchApi, messageFrom, num, OUTDATED, Preparation } from './batch-api';
import { Review, ReviewApi } from './review-api';
import { ReviewPanel } from './review-panel';
import { StatusChip } from './status-chip';

const REFRESH_MS = 4000;
const FINAL = ['ready_for_review', 'failed', 'blocked', 'superseded'];
/** What a person needs to know about each stage, and the run statuses that belong to it. */
const STAGES = [
  { label: 'Check the files haven’t changed', statuses: ['verifying_inputs'] },
  { label: 'Measure the data and find problems', statuses: ['profiling'] },
  { label: 'Agree on cleaning rules, then freeze them', statuses: ['generating_rules', 'plan_frozen'] },
  { label: 'Clean a copy in an isolated sandbox', statuses: ['executing'] },
  { label: 'Check every row of the result', statuses: ['validating_outputs', 'repairing'] },
  { label: 'Save the result for review', statuses: ['storing'] },
];
type Mark = 'done' | 'now' | 'stopped' | 'later';
const MARKS: Record<Mark, [icon: IconName, tone: string, word: string]> = {
  done: ['valid', 'text-teal', 'Done'], now: ['busy', 'text-ink', 'In progress'], stopped: ['alert', 'text-red', 'Stopped here'], later: ['empty', 'text-edge', 'Not started'],
};

/** What was already asked for, or null where that failed. */
export interface Ahead { run: Promise<Preparation | null>; review: Promise<Review | null> }

/** Shows only what the database recorded. There is no percentage, because nobody knows one. */
@Component({
  selector: 'app-preparation',
  imports: [Icon, ReviewPanel, StatusChip],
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
  protected readonly run = signal<Preparation | null>(null);
  protected readonly error = signal('');
  protected readonly marks = MARKS;
  protected readonly outdated = OUTDATED;
  private timer?: ReturnType<typeof setTimeout>;
  /** Asked for together with the preparation, because a finished one is followed by its review. */
  protected early?: Promise<Review | null>;

  protected readonly final = computed(() => FINAL.includes(this.run()?.status ?? ''));
  protected readonly chip = computed(() => { const s = this.run()!.status; return s === 'ready_for_review' ? 'prepared' : s === 'queued' || this.final() ? s : 'running'; });
  protected readonly stages = computed(() => {
    const run = this.run()!;
    const steps = run.steps.filter((s) => s.attempt === run.attempt);
    const last = steps.at(-1)?.status ?? '';
    const current = run.status === 'queued' ? -1 : STAGES.findIndex((s) => s.statuses.includes(last));
    return STAGES.map(({ label, statuses }, i) => {
      const mark: Mark = run.status === 'ready_for_review' || i < current ? 'done' : i > current ? 'later' : this.final() ? 'stopped' : 'now';
      const facts = [...steps].reverse().find((s) => statuses.includes(s.status) && s.facts)?.facts;
      return { label, mark, note: mark === 'later' || !facts ? '' : this.note(facts) };
    });
  });
  protected readonly repairs = computed(() => this.run()!.steps.filter((s) => s.attempt === this.run()!.attempt && s.status === 'repairing').length);

  constructor() {
    this.gone.onDestroy(() => clearTimeout(this.timer));
    // With a result, the review knows more: it may already be decided or loaded.
    effect(() => { const run = this.run(); if (run && !run.report) { this.stage.emit(run.status); this.outcome.emit(run.outcomeMessage ?? ''); } });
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
      } catch (e) {
        this.error.set(messageFrom(e));
        if (!this.run()) return this.outcome.emit('');
      }
    }
    if (!this.final()) this.timer = setTimeout(() => void this.refresh(), REFRESH_MS);
  }

  private note(f: Record<string, number> & { model?: string }): string {
    const n = (value: number, word: string) => `${num(value)} ${word}${value === 1 ? '' : 's'}`;
    if ('problems' in f) return `${n(f['rows'], 'row')}, ${n(f['problems'], 'problem')} found`;
    // A repair adds rules, so the count comes from the plan in use and not from the stage that wrote the first one.
    if ('rules' in f) return `${n(this.run()!.rules?.length ?? f['rules'], 'rule')} frozen${this.run()!.planVersion ? ` in plan version ${this.run()!.planVersion}` : ''}${f.model ? `, with ideas from ${f.model}` : ', without AI'}${f['refused'] ? `. ${n(f['refused'], 'idea')} not used` : ''}`;
    if ('checks' in f) return f['failed'] ? `${f['failed']} of ${n(f['checks'], 'check')} failed` : `All ${n(f['checks'], 'check')} passed`;
    return '';
  }
}
