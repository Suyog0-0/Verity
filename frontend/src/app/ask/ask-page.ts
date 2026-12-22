import { NgTemplateOutlet } from '@angular/common';
import { Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { messageFrom } from '../ingest/batch-api';
import { Icon } from '../ui/icon';
import { AnswerChart } from './answer-chart';
import { AskAnswer, AskApi, columnName, shownNumber } from './ask-api';

@Component({
  imports: [AnswerChart, Icon, NgTemplateOutlet],
  templateUrl: './ask-page.html',
})
export class AskPage {
  private readonly api = inject(AskApi);
  private readonly box = viewChild.required<ElementRef<HTMLTextAreaElement>>('box');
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
  protected readonly answer = signal<AskAnswer | null>(null);
  protected readonly columnName = columnName;

  /** Example and follow-up buttons vanish when pressed, so the keyboard goes back to the question box. */
  protected choose(question: string) {
    this.question.set(question);
    this.box().nativeElement.focus();
    void this.ask();
  }

  protected enter(event: Event) {
    if ((event as KeyboardEvent).isComposing || (event as KeyboardEvent).shiftKey) return;
    event.preventDefault();
    void this.ask();
  }

  protected async ask() {
    const question = this.question().trim();
    if (question.length < 3 || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.answer.set(null);
    try {
      this.answer.set(await this.api.ask(question));
    } catch (e) {
      this.error.set(messageFrom(e));
    } finally {
      this.busy.set(false);
    }
  }

  protected shown(value: string | number | null, name: string): string {
    if (value === null) return '–';
    // A year is a label, not an amount: 2025, not 2,025.
    return typeof value === 'number' ? (/(^|_)year$/.test(name) ? String(value) : shownNumber(value)) : value;
  }
  protected readonly number = shownNumber;
}
