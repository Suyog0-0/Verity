import { Component, computed, input, signal } from '@angular/core';
import { Preparation } from './batch-api';
import { statusOf } from './status-chip';

type State = 'done' | 'working' | 'queued' | 'you' | 'stopped' | 'closed' | 'held' | 'later' | 'skipped';
export interface Step { name: string; state: State; word: string; about: string }

/** Every step from the first upload to the loaded rows: who acts in it, and what they do. */
const STEPS: [name: string, who: 'You' | 'Verity', about: string][] = [
  ['Upload', 'You', 'You add the files and finish the batch.'],
  ['Questions', 'Verity', 'Verity reads the files and asks about what only you can know.'],
  ['Plan', 'You', 'Verity writes a cleaning plan. You approve it, or not.'],
  ['Cleaning', 'Verity', 'Verity cleans copies of the files. Your uploads never change.'],
  ['Result', 'You', 'You look at the cleaned files and approve them, or not.'],
  ['Checks', 'Verity', 'Verity checks every row of the files you approved.'],
  ['Review', 'You', 'You decide whether the clean rows are loaded.'],
  ['Loading', 'Verity', 'Verity adds the clean rows to your data.'],
];
const [UPLOAD, QUESTIONS, PLAN, CLEANING, RESULT, CHECKS, REVIEW, LOADING] = STEPS.keys();

/** The step each status belongs to, and what is going on in it. A status that isn't here is an open batch that waits for its files. */
const PLACES: Record<string, [at: number, state: State]> = {
  uploading: [UPLOAD, 'working'], rejected: [UPLOAD, 'stopped'], on_hold: [UPLOAD, 'held'],
  verifying_inputs: [QUESTIONS, 'working'], profiling: [QUESTIONS, 'working'], awaiting_answers: [QUESTIONS, 'you'],
  generating_rules: [PLAN, 'working'], plan_frozen: [PLAN, 'working'], awaiting_approval: [PLAN, 'you'], plan_rejected: [PLAN, 'closed'],
  checking_approval: [CLEANING, 'working'], executing: [CLEANING, 'working'],
  awaiting_output_review: [RESULT, 'you'], output_rejected: [RESULT, 'closed'],
  checking_output: [CHECKS, 'working'], validating_outputs: [CHECKS, 'working'], repairing: [CHECKS, 'working'], storing: [CHECKS, 'working'],
  ready_for_review: [REVIEW, 'you'], result_rejected: [REVIEW, 'closed'],
  approved: [LOADING, 'queued'], loading: [LOADING, 'working'], load_failed: [LOADING, 'stopped'],
  loaded: [STEPS.length, 'done'],
};
const WORDS: Partial<Record<State, string>> = { done: 'Done', working: 'In progress', queued: 'Waiting for a worker', you: 'Your turn', closed: 'Rejected', held: 'On hold', skipped: 'Not part of this batch' };

/** What comes next: when the step waits for the person, and when Verity is at work. */
const FILES = 'Once every file is valid and you finish the batch, Verity reads the files and asks about anything only you can know.';
const NEXT: [you: string, verity: string][] = [
  [FILES, FILES],
  ['When you send your answers, Verity writes a cleaning plan. Nothing is cleaned until you approve it.', 'Verity asks you about anything it can’t know, then writes a cleaning plan for you to approve.'],
  ['When you approve, Verity cleans copies of your files and shows you the result.', 'You read the plan. Nothing is cleaned until you approve it.'],
  ['', 'You look at the cleaned files. The final checks wait until you approve them.'],
  ['When you approve, Verity checks every row of exactly these files. The last decision is yours.', ''],
  ['', 'If every check passes, you decide whether the clean rows are loaded.'],
  ['When you approve, Verity loads the clean rows. Nothing is loaded before that.', ''],
  ['', 'Either every clean row is loaded or none is. Then you can ask questions about your data.'],
];

/** Where a batch is, only from what the database recorded. `run` is the preparation of a finished batch. */
export function pathOf(status: string, revision: number, run: Preparation | null): { steps: Step[]; at: number; next: string } {
  const now = status === 'ready_for_processing' ? run?.status ?? 'queued' : status;
  const asked = !!run?.steps.some((s) => s.facts?.['questions']);
  const [at, state]: [number, State] =
    now === 'queued' ? [run?.outputApproved ? CHECKS : run?.approved ? CLEANING : asked || run?.planVersion ? PLAN : QUESTIONS, 'queued']
    : ['failed', 'blocked', 'superseded'].includes(now) ? [PLACES[run?.steps.at(-1)?.status ?? '']?.[0] ?? QUESTIONS, 'stopped']
    : PLACES[now] ?? [UPLOAD, 'you'];
  const steps = STEPS.map(([name, who, about], i): Step => {
    if (i > at) return { name, state: 'later', word: who, about };
    if (i === at) return { name, state, about, word: state === 'stopped' ? statusOf(now)[0] : i === UPLOAD && state === 'you' && revision > 1 ? 'Reopened' : WORDS[state]! };
    // Batches from before these two approvals existed never had them, so they aren't shown as given.
    if ((i === PLAN && !run?.approved) || (i === RESULT && !run?.outputApproved)) return { name, state: 'skipped', word: WORDS.skipped!, about: 'This batch was prepared before Verity asked for this approval.' };
    if (i === QUESTIONS && !asked) return { name, state: 'done', word: WORDS.done!, about: 'Verity read the files. Nothing had to be asked.' };
    return { name, state: 'done', word: WORDS.done!, about };
  });
  const next = state === 'held' ? 'Nothing moves until an administrator removes the hold.'
    : now === 'load_failed' ? 'Your approval still stands. You can try the load again, or revise the batch.'
    : now === 'rejected' ? 'Replace the rejected file. Then you can finish the batch.'
    : state === 'stopped' || state === 'closed' ? 'This revision goes no further. To try again, revise the batch and finish it once more.'
    : at === STEPS.length ? ''
    : `${state === 'queued' ? `This step starts when the ${at === LOADING ? 'loading' : 'preparation'} worker runs. You don’t have to wait here. ` : ''}${NEXT[at][state === 'you' ? 0 : 1]}`;
  return { steps, at, next };
}

/** The whole way of a batch in one line, and what comes next. On small screens it's one bar of strokes until the list is opened. */
@Component({
  selector: 'app-path',
  host: { class: 'block pt-6 sm:pt-8' },
  template: `
    <!-- The list below says the same to screen readers. -->
    <p class="mb-2.5 flex items-baseline justify-between gap-4 lg:hidden" aria-hidden="true">
      @if (path(); as p) { <span class="font-semibold">{{ p.at < p.steps.length ? 'Step ' + (p.at + 1) + ' of ' + p.steps.length + ': ' + p.steps[p.at].name : 'All ' + p.steps.length + ' steps are done' }}</span><span class="text-right text-xs text-muted">{{ p.steps[p.at]?.word }}</span> }
      @else { <span class="skeleton h-5 w-40"></span> }
    </p>
    <ol class="path" [class.is-open]="open()" aria-label="Steps">
      @for (s of path()?.steps ?? blank; track $index) {
        <li [class]="s.state" [attr.aria-current]="path()?.at === $index ? 'step' : null">
          <div [class.max-lg:sr-only]="!open()">
            @if (s.name) {
              <p class="font-semibold" [class.text-muted]="s.state === 'later' || s.state === 'skipped'">{{ s.name }}</p>
              <p class="text-xs text-muted"><span class="sr-only">{{ s.state === 'later' ? 'To come: ' : '' }}</span>{{ s.word }}</p>
              @if (open()) { <p class="mt-1 text-xs text-muted">{{ s.about }}</p> }
            } @else { <span class="skeleton block h-5 w-16"></span><span class="skeleton mt-1 block h-4 w-12"></span> }
          </div>
        </li>
      }
    </ol>
    <div class="mt-3 flex flex-wrap items-baseline justify-between gap-x-8">
      <p class="min-h-6 max-w-[80ch]" [class.max-lg:hidden]="path() && !path()!.next">@if (path()?.next) { <span class="font-semibold">Next:</span> {{ path()!.next }} }</p>
      <button class="link min-h-11 cursor-pointer sm:pointer-fine:min-h-6" [class.invisible]="!path()" [attr.aria-expanded]="open()" (click)="open.set(!open())">{{ open() ? 'Hide the steps' : 'What each step does' }}</button>
    </div>
  `,
})
export class Path {
  readonly status = input('');
  readonly revision = input(1);
  /** Undefined while it's on its way, null for a batch that has none. */
  readonly run = input<Preparation | null>();
  protected readonly open = signal(false);
  protected readonly path = computed(() => (!this.status() || this.run() === undefined ? null : pathOf(this.status(), this.revision(), this.run()!)));
  protected readonly blank: Step[] = STEPS.map(() => ({ name: '', state: 'later', word: '', about: '' }));
}
