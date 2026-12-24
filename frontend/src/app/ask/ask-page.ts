import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { Subscription } from 'rxjs';
import { messageFrom } from '../ingest/batch-api';
import { Mark } from '../ui/brand';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { AnswerChart } from './answer-chart';
import { AskAnswer, AskApi, AskStep, columnName, drawnColumn, shown } from './ask-api';

/** What the API does for a question, in this order. It reports each one, and nothing is shown as started or done until it has. */
const STAGES = [
  { stage: 'model', label: 'Write the query', about: 'An AI model turns the question into one database query. It never sees your data.' },
  { stage: 'check', label: 'Check the query', about: 'Verity refuses anything but a single query that only reads.' },
  { stage: 'plan', label: 'Check the plan', about: 'The database says what it would read, and how much, before it reads anything.' },
  { stage: 'run', label: 'Run the query', about: 'It reads your approved rows only. The numbers are worked out from what comes back.' },
] as const;
const REFUSED = { model: '', check: 'The check refused a query.', plan: 'The database refused a query before running it.', run: 'A query failed while it ran.' };
/** The title while it works: the last thing the API said it began. Checking the query and its plan take a moment together, so they share one. */
const NOW = { model: 'Writing the query', check: 'Checking the query', plan: 'Checking the query', run: 'Reading your data' };
const WORDS = { waiting: 'Waiting', active: 'Now', done: 'Done', failed: 'Failed' };

@Component({
  imports: [AnswerChart, Doing, Icon, Mark, NgTemplateOutlet],
  templateUrl: './ask-page.html',
})
export class AskPage {
  private readonly api = inject(AskApi);
  private readonly box = viewChild.required<ElementRef<HTMLTextAreaElement>>('box');
  private asking?: Subscription;
  private clock?: ReturnType<typeof setInterval>;
  protected readonly examples = [
    'What is the average claim amount by age group?',
    'How many claims were made each month in 2025?',
    'Which policy type has the highest total premium?',
    'What share of claims is rejected in each region?',
  ];
  protected readonly maxLength = 500;
  protected readonly question = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  /** The API kept the question from the AI model, so asking the same again can't help. */
  protected readonly unsent = signal(false);
  protected readonly answer = signal<AskAnswer | null>(null);
  protected readonly steps = signal<AskStep[]>([]);
  protected readonly stopped = signal(false);
  /** Whole seconds since the question was sent, and when the last step arrived. */
  protected readonly seconds = signal(0);
  private readonly heard = signal(0);
  protected readonly columnName = columnName;
  protected readonly drawnColumn = drawnColumn;
  protected readonly shown = shown;
  protected readonly range = /(\d+-\d[\d-]*)/; // 2025-10 and 30-39 stay on one line

  /** Every stage as it stands now. A model that is asked again starts them over. */
  protected readonly stages = computed(() => {
    const now = new Map<string, AskStep>();
    for (const step of this.steps()) {
      if (step.stage === 'model') now.clear();
      now.set(step.stage, step);
    }
    return STAGES.map((s) => {
      const step = now.get(s.stage);
      // Without an answer nothing is still going on, whatever the last event was.
      const state = step?.state === 'active' && !this.busy() ? 'failed' : (step?.state ?? 'waiting');
      return { ...s, state, word: state === 'waiting' && !this.busy() ? 'Not reached' : WORDS[state], model: step?.model ? `${step.model} (${step.provider})` : '' };
    });
  });
  /** What went wrong on the way, each thing once. */
  protected readonly setbacks = computed(() => [...new Set(this.steps().filter((s) => s.state === 'failed').map((s) => REFUSED[s.stage] || `${s.model} ${s.note}.`))]);
  protected readonly now = computed(() => {
    const begun = this.steps().filter((s) => s.state === 'active');
    const last = begun.at(-1);
    const models = begun.filter((s) => s.stage === 'model');
    return !last ? 'Sending your question' : last.stage !== 'model' || models.length === 1 ? NOW[last.stage]
      : models.at(-2)!.model === last.model ? 'Writing the query again' : 'Asking another model';
  });
  /** A long wait, explained by what is really going on. Before the first step the note of the app's shell says why. */
  protected readonly long = computed(() => {
    const last = this.steps().at(-1);
    return !last || this.seconds() < 8 ? ''
      : this.seconds() - this.heard() >= 45 ? 'Nothing new has arrived for a while, so the connection may be lost. You can stop and ask again.'
      : last.stage === 'model' && last.state === 'active' ? 'This is taking longer than usual. A busy model can need half a minute. If it doesn’t answer, Verity asks the next one on its list.' : '';
  });
  /** For screen readers: which model is asked, and the answer. The other stages take a moment, and would only talk over each other. */
  protected readonly said = computed(() => {
    const model = this.steps().filter((s) => s.stage === 'model' && s.state === 'active').at(-1)?.model;
    return this.busy() ? `Working out the answer. ${this.setbacks().at(-1) ?? ''} ${model ? `Asking ${model}.` : ''} ${this.long()}` : this.stopped() ? 'Stopped. Your question is still here.' : (this.answer()?.headline ?? '');
  });

  /** One number on its own is shown as a figure under its name. */
  protected readonly figure = computed(() => {
    const [only, ...more] = this.answer()?.keyNumbers ?? [];
    return only && !more.length && this.answer()!.headline === `${only.label}: ${only.text}` ? only : null;
  });
  /** The answer in words, cut so that every second part is one of its key numbers, which get marked. */
  protected readonly headline = computed(() => {
    const { headline = '', keyNumbers = [] } = this.answer() ?? {};
    const numbers = keyNumbers.map((k) => k.text.replace(/[.]/g, '\\.')).join('|');
    return numbers ? headline.split(new RegExp(`(?<![\\p{L}\\d.,-])(${numbers})(?![\\d-]|[.,]\\d)`, 'u')) : [headline];
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.asking?.unsubscribe();
      clearInterval(this.clock);
    });
  }

  /** The button that was pressed vanishes, so the keyboard goes back to the question box. */
  protected choose(question: string) {
    this.question.set(question);
    this.box().nativeElement.focus();
    this.ask();
  }

  protected enter(event: Event) {
    if ((event as KeyboardEvent).isComposing || (event as KeyboardEvent).shiftKey) return;
    event.preventDefault();
    this.ask();
  }

  protected ask() {
    const question = this.question().trim();
    if (question.length < 3 || this.busy()) return;
    this.busy.set(true);
    this.stopped.set(false);
    this.error.set('');
    this.answer.set(null);
    this.steps.set([]);
    this.seconds.set(0);
    this.heard.set(0);
    const began = Date.now();
    this.clock = setInterval(() => this.seconds.set(Math.floor((Date.now() - began) / 1000)), 1000);
    void import('./answer-chart').catch(() => {}); // most of this page's code: fetched while the model works, so opening the page doesn't wait for it
    this.asking = this.api.ask(question).subscribe({
      next: (e) => {
        this.heard.set(this.seconds());
        if ('step' in e) this.steps.update((steps) => [...steps, e.step]);
        else this.answer.set(e.answer);
      },
      error: (e) => {
        this.error.set(messageFrom(e));
        this.unsent.set(e?.error?.code === 'question_not_sent');
        this.finish();
      },
      complete: () => this.finish(),
    });
  }

  private finish() {
    clearInterval(this.clock);
    this.busy.set(false);
  }

  protected stop() {
    this.asking?.unsubscribe();
    this.finish();
    this.stopped.set(true);
    this.steps.set([]);
    this.box().nativeElement.focus();
  }
}
