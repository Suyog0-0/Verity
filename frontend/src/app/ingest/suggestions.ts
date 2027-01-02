import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, output, signal, untracked } from '@angular/core';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { AiPermissionPanel } from './ai-permission';
import { listOf, messageFrom } from './batch-api';
import { PlanApi, Question, Suggestion, SuggestionUse, Suggestions } from './plan-api';

export const FAILED: Record<string, string> = { invalid_response: 'Its answer didn’t pass Verity’s checks, so nothing of it is shown.', timed_out: 'It took too long.', no_permission: 'You haven’t allowed this use of AI, or took it back.', limit_reached: 'Your requests for today are used up.', no_room: 'The AI is busy, or its free allowance is used up. Try again later.', not_cleared: 'Verity sent nothing, because its own privacy check stopped the request.', too_large: 'There is too much to describe in one request.', internal: 'Something went wrong in Verity.' };
export const WARNING: Record<string, string> = { looks_inconsistent: 'Looks inconsistent', looks_wrong: 'Looks wrong', looks_personal: 'Looks like personal details', other_dataset: 'Looks like another kind of file', not_supported: 'Verity can’t do this' };
/** A provider for tests. Its words are never shown as the work of an AI. */
export const isTest = (provider: string | null | undefined) => !!provider?.startsWith('fake');

/**
 * What an AI suggests for the open questions. Without a provider the API says that it isn't available, and then nothing of this is on the page.
 * It answers nothing: a person uses a suggestion, or answers the question below in their own way. An answer that is already there is never replaced.
 */
@Component({
  selector: 'app-suggestions',
  imports: [AiPermissionPanel, Doing, Icon],
  template: `
    @if (view(); as v) { @if (v.available) {
      <section class="mt-6 border-y border-line py-5" aria-labelledby="suggestions">
        <h3 id="suggestions" tabindex="-1" class="text-xl font-bold outline-none">{{ simulated() ? 'Simulated suggestions' : 'Suggestions from AI' }}</h3>
        @if (simulated()) { <p class="notice mt-3 bg-marker-tint"><app-icon name="alert" /><span>These come from a test program. No AI was asked.</span></p> }
        <div role="status">
          @if (v.status === 'working') { <p class="mt-2 text-muted">Suggestions are being made. <button class="link cursor-pointer" (click)="load()">Look again</button></p> }
          @if (v.status === 'failed') { <p class="mt-2">No suggestions this time. {{ failed(v.failure) }} You can answer the questions yourself.</p> }
          @if (v.status === 'kept_back') { <p class="mt-2 max-w-[70ch] text-muted">AI isn’t asked about these questions. The reasons are below. Nothing was sent. You can answer them yourself.</p> }
          @if (v.status === 'ready') { <p class="mt-2 max-w-[70ch] text-muted">Nothing is answered until you use a suggestion. Verity can’t tell whether one is right. If one is wrong, answer that question below instead.</p> }
        </div>
        <div role="alert">@if (error()) { <p class="notice mt-3 bg-red-tint text-red"><app-icon name="alert" /><span>{{ error() }}</span></p> }</div>
        @if (v.status === 'none' || v.status === 'failed') {
          @if (v.left) {
            <p class="mt-2 max-w-[70ch] text-muted">AI can suggest answers. It gets sentences that Verity writes about your files, such as “the name of c3 is about region”. It never gets a row, a count, or a name or value as your file has it. Verity leaves out what looks personal, though no filter finds everything.</p>
            <app-ai-permission purpose="cleaning_plan" [(allowed)]="allowed" />
            @if (allowed()) { <button class="btn btn-secondary mt-4 min-h-12 max-sm:w-full" [attr.aria-disabled]="asking() || busy() || null" (click)="ask()"><app-doing [busy]="asking()" now="Asking…">{{ v.status === 'failed' ? 'Try again' : 'Suggest answers' }}</app-doing></button> }
          } @else { <p class="mt-2 text-muted">Suggestions can’t be made again for this preparation.</p> }
        }
        <ul class="mt-2 divide-y divide-line">@for (i of v.items; track $index) {
          <li class="py-4">
            <p class="text-sm text-muted first-letter:uppercase">{{ i.dataset }}{{ i.field ? ', ' + i.field : '' }}</p>
            @switch (i.kind) {
              @case ('answer') { <p class="font-semibold wrap-anywhere">{{ list(i.from) }}</p> }
              @case ('meaning') {
                <p class="font-semibold wrap-anywhere">{{ i.ask }}</p>
                <ul class="mt-1 flex flex-wrap gap-x-6 gap-y-1">@for (m of i.values; track m.value) { <li>{{ m.value }} <span aria-hidden="true">→</span><span class="sr-only">means</span>&ngsp;<span class="font-semibold">{{ m.means }}</span></li> }</ul>
              }
              @case ('unclear') { <p class="font-semibold wrap-anywhere">Not clear: {{ i.ask }}</p> }
              @default { <p class="font-semibold">{{ warning(i.warning) }}</p> }
            }
            <p class="mt-1 max-w-[70ch] wrap-anywhere">{{ i.reason }}</p>
            @if (i.check) { <p class="mt-1 max-w-[70ch] font-semibold wrap-anywhere">{{ i.check }}</p> }
            @if (i.alike?.length) { <p class="mt-1 max-w-[70ch] font-semibold wrap-anywhere">This is a guess: the AI was told exactly the same about {{ list(i.alike!) }}. Look at your file before you use it.</p> }
            @if (i.confidence !== null) { <p class="mt-1 text-sm text-muted">{{ percent(i.confidence) }}% sure by its own estimate. Nobody measured this.</p> }
            @if (i.evidence.length) { <details class="mt-1"><summary>What Verity measured</summary><ul class="list-disc pb-2 pl-5 text-muted">@for (e of i.evidence; track $index) { <li class="wrap-anywhere">{{ e }}</li> }</ul></details> }
            @if (i.unused.length) { <p class="mt-1 text-sm text-muted">Verity has no question about {{ list(i.unused) }}, so that meaning can’t be used yet.</p> }
            @if (open(i); as uses) {
              @if (uses.length) { <button class="btn btn-secondary mt-3 max-sm:w-full" [disabled]="busy()" (click)="use.emit(uses)">{{ i.check ? 'I looked, use this answer' : uses.length === 1 ? 'Use this answer' : 'Use these ' + uses.length + ' answers' }}</button> }
              @else if (i.uses.length) { <p class="mt-2 text-sm text-muted">You have answered this.</p> }
            }
          </li>
        }</ul>
        @if (v.withheld?.length) { <details class="mt-2"><summary>{{ v.status === 'none' || v.status === 'kept_back' ? 'What stays in Verity' : 'What wasn’t sent' }}</summary><ul class="list-disc pb-2 pl-5 text-muted">@for (w of v.withheld; track $index) { <li class="wrap-anywhere">{{ w }}</li> }</ul></details> }
        @if (v.status === 'ready') { <app-ai-permission purpose="cleaning_plan" /> }
      </section>
    } }
  `,
})
export class SuggestionsPanel {
  private readonly api = inject(PlanApi);
  private readonly gone = inject(DestroyRef);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  readonly batch = input.required<string>();
  readonly run = input.required<string>();
  readonly questions = input.required<Question[]>();
  readonly busy = input.required<boolean>();
  /** The answers to give, for questions that have none yet. */
  readonly use = output<SuggestionUse[]>();

  protected readonly view = signal<Suggestions | null>(null);
  protected readonly allowed = signal(false);
  protected readonly asking = signal(false);
  protected readonly error = signal('');
  protected readonly simulated = computed(() => isTest(this.view()?.provider));
  /** Other questions need other suggestions. An answer changes neither. */
  private readonly asked = computed(() => this.questions().map((q) => q.id).join());

  protected readonly list = listOf;
  protected readonly percent = (n: number) => Math.round(n * 100);
  protected readonly failed = (why: string | null) => FAILED[why ?? ''] ?? 'The AI couldn’t be reached.';
  protected readonly warning = (kind: string | null) => WARNING[kind ?? ''] ?? 'Unusual';
  protected open = (i: Suggestion) => i.uses.filter((u) => this.questions().some((q) => q.id === u.question && !q.answers.length));

  constructor() {
    effect(() => { this.asked(); untracked(() => void this.load()); });
  }

  /** The questions work without this, so a failure leaves it out instead of worrying anyone. */
  protected async load() {
    this.view.set(await this.api.suggestions(this.batch(), this.gone).catch(() => null));
  }

  protected async ask() {
    if (this.asking() || this.busy()) return;
    this.asking.set(true);
    this.error.set('');
    try {
      this.view.set(await this.api.suggest(this.batch(), this.run()));
      // The button that was pressed vanishes. Somebody who went on elsewhere meanwhile stays there.
      if (this.host.nativeElement.contains(document.activeElement)) afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('#suggestions')?.focus(), { injector: this.injector });
    } catch (e) {
      this.error.set(messageFrom(e));
    }
    this.asking.set(false);
  }
}
