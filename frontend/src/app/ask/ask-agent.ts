import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, output, signal, untracked } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription } from 'rxjs';
import { AiPermissionPanel } from '../ingest/ai-permission';
import { messageFrom } from '../ingest/batch-api';
import { isTest } from '../ingest/suggestions';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { AnswerTable } from './answer-table';
import { AgentAnswer, AskApi } from './ask-api';

const TITLES = { answered: 'Answer', unclear: 'Which do you mean?', refused: 'No answer to that', unavailable: 'No answer this time' };

/** For a question that Verity's own rules can't read. Nothing is sent until a person presses the button. */
@Component({
  selector: 'app-ask-agent',
  imports: [AiPermissionPanel, AnswerTable, Doing, Icon],
  template: `
    <section aria-labelledby="agent">
      <h2 id="agent" tabindex="-1" class="text-base outline-none">{{ !answer() ? 'Or ask AI' : test() ? 'Simulated answer' : title() }}</h2>
      @if (!answer()) {
        <p class="mt-2 max-w-[65ch] text-muted">An AI can choose queries for this question. It gets a list of fixed terms, such as “record: claims”, and never your own words, your limits (a region, an age or a date) or any number from your data. Verity adds your limits, runs the queries and writes the answer.</p>
        <app-ai-permission purpose="ask" [(allowed)]="allowed" />
        @if (allowed()) { <button type="button" class="btn btn-secondary mt-4 min-h-12 max-sm:w-full" [attr.aria-disabled]="busy() || null" (click)="ask()"><app-doing [busy]="busy()" now="Asking AI…">Ask AI</app-doing></button> }
      }
      <div role="alert">@if (error()) { <p class="notice mt-3 bg-red-tint text-red"><app-icon name="alert" /><span>{{ error() }}</span></p> }</div>
      <div role="status">
        @if (answer(); as a) {
          @if (test()) { <p class="notice mt-3 bg-marker-tint"><app-icon name="alert" /><span>This comes from a test program. No AI was asked.</span></p> }
          <p class="mt-3 max-w-[65ch] wrap-anywhere" [class]="a.outcome === 'answered' ? 'display text-answer' : 'text-lg'">{{ a.headline }}</p>
          @if (!a.sent.length) { <p class="mt-3 max-w-[65ch] text-muted">No AI was asked, and nothing was sent.</p> }
          @for (n of a.notes; track n) { <p class="mt-3 max-w-[65ch] text-muted">{{ n }}</p> }
        }
      </div>
      @if (answer(); as a) {
        @if (a.choices.length) {
          <ul class="mt-3 grid gap-x-14 border-t-2 border-ink lg:grid-cols-2">
            @for (q of a.choices; track q) {
              <li class="border-b border-line"><button type="button" class="group flex min-h-16 w-full cursor-pointer items-center justify-between gap-4 py-3 text-left text-lg font-semibold" (click)="choose.emit(q)">
                <span class="decoration-2 underline-offset-4 group-hover:underline">{{ q }}</span><app-icon name="next" class="text-teal" /></button></li>
            }
          </ul>
        }
        @if (a.outcome === 'answered') {
          <h3 class="mt-8 text-base font-semibold">What the numbers are</h3>
          <p class="mt-1 max-w-[65ch] text-muted">{{ !a.sent.length ? 'Verity’s fixed rules' : test() ? 'A test program' : 'An AI' }} chose these queries, and Verity counted the numbers in your data. Check that the queries ask what you mean.</p>
          <ul class="mt-3 border-t border-line">
            @for (e of a.evidence; track e.id) {
              <li class="border-b border-line py-4"><p class="wrap-anywhere"><span class="mr-2 font-semibold">[{{ e.id }}]</span>{{ e.result.question }}</p>
                <app-answer-table class="mt-3 block min-w-0" [answer]="e.result" />
                @if (e.result.detail?.limits?.length) { <details class="mt-2"><summary class="min-h-11 cursor-pointer content-center font-semibold sm:pointer-fine:min-h-9">What to keep in mind</summary>
                  <ul class="max-w-[65ch] text-muted">@for (l of e.result.detail!.limits; track l) { <li class="py-1">{{ l }}</li> }</ul></details> }</li>
            }
            @for (c of a.calculations; track c.id) {
              <li class="flex flex-wrap items-baseline justify-between gap-x-4 border-b border-line py-3"><span><span class="mr-2 font-semibold">[{{ c.id }}]</span>{{ c.says }}</span><span class="font-semibold tabular-nums">{{ c.value }}</span></li>
            }
          </ul>
        }
        @if (a.sent.length) {
          <details class="mt-4"><summary class="min-h-11 cursor-pointer content-center font-semibold sm:pointer-fine:min-h-9">What the AI was given</summary>
            <p class="max-w-[65ch] text-muted">Only this list, without your limits. A name such as “a1” stands for a limit that only Verity knows. No result was sent.</p>
            <ul class="max-w-[65ch] text-muted">@for (part of a.sent; track $index) { <li class="py-1">{{ part }}</li> }</ul></details>
          <app-ai-permission purpose="ask" />
        }
      }
    </section>
  `,
})
export class AskAgent {
  private readonly api = inject(AskApi);
  private readonly gone = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private asking?: Subscription;
  readonly question = input.required<string>();
  /** One of the meanings it offers. Verity's own rules can answer it. */
  readonly choose = output<string>();

  protected readonly answer = signal<AgentAnswer | null>(null);
  protected readonly allowed = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly test = computed(() => isTest(this.answer()?.provider));
  protected readonly title = computed(() => TITLES[this.answer()!.outcome]);

  constructor() {
    // Another question: what was said about the last one goes, also when it is still on its way.
    effect(() => { this.question(); untracked(() => { this.asking?.unsubscribe(); this.answer.set(null); this.busy.set(false); this.error.set(''); }); });
  }

  protected ask() {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.asking = this.api.askAi(this.question()).pipe(takeUntilDestroyed(this.gone)).subscribe({
      next: (a) => {
        this.answer.set(a);
        this.busy.set(false);
        // The button that was pressed vanishes. Somebody who writes the next question meanwhile stays there.
        if (this.host.nativeElement.contains(document.activeElement)) afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('#agent')?.focus(), { injector: this.injector });
      },
      error: (e) => { this.error.set(messageFrom(e)); this.busy.set(false); },
    });
  }
}
