import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, signal, viewChild } from '@angular/core';
import { Subscription } from 'rxjs';
import { messageFrom } from '../ingest/batch-api';
import { Mark } from '../ui/brand';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { AnswerChart } from './answer-chart';
import { AnswerTable } from './answer-table';
import { AskAgent } from './ask-agent';
import { AskAnswer, AskApi, AskStep, columnName, shown } from './ask-api';

/** What the API does for a question, in this order. It reports each one, and nothing is shown as started or done until it has. */
const STAGES = [
  { stage: 'read', label: 'Understand the question', about: 'Verity’s own fixed rules read it. No AI is used, and it isn’t sent to anyone else.' },
  { stage: 'check', label: 'Prepare a safe query', about: 'Only fields that exist, and only reading. What you typed never becomes part of the query’s code.' },
  { stage: 'plan', label: 'Check the plan', about: 'The database says what it would read, and how much, before it reads anything.' },
  { stage: 'run', label: 'Run the query', about: 'It reads your approved rows only. The numbers are worked out from what comes back.' },
] as const;
/** The title while it works: the last thing the API said it began. */
const NOW = { read: 'Understanding the question', check: 'Preparing a safe query', plan: 'Checking the plan', run: 'Running the query' };
/** Why there is no answer, as a title. The headline below it gives the exact reason. */
const REASONS = {
  unclear: 'Please make that clearer', word: 'A word Verity can’t place', missing: 'Not in the loaded data', records: 'Verity answers about groups',
  calculation: 'Not something Verity works out', conflict: 'Those limits rule each other out', several: 'One question at a time',
};
const WORDS = { waiting: 'Waiting', active: 'Now', done: 'Done', failed: 'Failed' };

@Component({
  imports: [AnswerChart, AnswerTable, AskAgent, Doing, Icon, Mark, NgTemplateOutlet],
  templateUrl: './ask-page.html',
})
export class AskPage {
  private readonly api = inject(AskApi);
  private readonly box = viewChild.required<ElementRef<HTMLTextAreaElement>>('box');
  private asking?: Subscription;
  /** How Verity read the last question it answered. Only this page knows it, and only until it is left. */
  private before?: string;
  private clock?: ReturnType<typeof setInterval>;
  protected readonly examples = [
    'What is the average claim amount by age group?',
    'How many claims were made each month in 2025?',
    'Which policy type has the highest total annual premium?',
    'What share of claims is rejected in each region?',
  ];
  protected readonly maxLength = 500;
  protected readonly question = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  /** It seemed to hold an id, a contact detail or an exact day, so asking the same again can't help. */
  protected readonly refused = signal(false);
  protected readonly answer = signal<AskAnswer | null>(null);
  protected readonly steps = signal<AskStep[]>([]);
  protected readonly stopped = signal(false);
  /** Whole seconds since the question was sent, and when the last step arrived. */
  protected readonly seconds = signal(0);
  private readonly heard = signal(0);
  protected readonly columnName = columnName;
  protected readonly shown = shown;
  protected readonly range = /(\d+-\d[\d-]*)/; // 2025-10 and 30-39 stay on one line

  /** Every stage as it stands now. */
  protected readonly stages = computed(() => {
    const now = new Map(this.steps().map((step) => [step.stage, step.state]));
    return STAGES.map((s) => {
      const last = now.get(s.stage);
      // Without an answer nothing is still going on, whatever the last event was.
      const state = last === 'active' && !this.busy() ? 'failed' : (last ?? 'waiting');
      return { ...s, state, word: state === 'waiting' && !this.busy() ? 'Not reached' : WORDS[state] };
    });
  });
  protected readonly now = computed(() => {
    const last = this.steps().filter((s) => s.state === 'active').at(-1);
    return last ? NOW[last.stage] : 'Sending your question';
  });
  /** Before the first step the note of the app's shell says why it takes long. */
  protected readonly long = computed(() => this.steps().length && this.seconds() - this.heard() >= 45 ? 'Nothing new has arrived for a while, so the connection may be lost. You can stop and ask again.' : '');
  /** For screen readers: that it works, and then the answer. The stages take a moment, and would only talk over each other. */
  protected readonly said = computed(() => this.busy() ? `Working out the answer. ${this.long()}` : this.stopped() ? 'Stopped. Your question is still here.'
    : this.answer()?.unclear ? `${this.answer()!.headline} ${this.answer()!.followUps.length} ${this.answer()!.followUps.length === 1 ? 'choice follows' : 'choices follow'}.` : (this.answer()?.headline ?? ''));

  protected readonly title = computed(() => {
    const a = this.answer();
    if (this.error()) return this.refused() ? 'Please change the question' : 'No answer this time';
    return a?.answered ? 'Answer' : a?.unclear ? 'Which do you mean?' : a?.reason ? REASONS[a.reason] : 'No answer to that';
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
    void import('./answer-chart').catch(() => {}); // most of this page's code: fetched while the API works, so opening the page doesn't wait for it
    this.asking = this.api.ask(question, this.before).subscribe({
      next: (e) => {
        this.heard.set(this.seconds());
        if ('step' in e) this.steps.update((steps) => [...steps, e.step]);
        else {
          this.answer.set(e.answer);
          this.before = e.answer.detail?.read ?? this.before;
        }
      },
      error: (e) => {
        this.error.set(messageFrom(e));
        this.refused.set(e?.error?.code === 'question_refused');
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
