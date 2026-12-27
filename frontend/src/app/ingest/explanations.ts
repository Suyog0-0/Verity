import { Component, computed, DestroyRef, effect, inject, input, signal, untracked } from '@angular/core';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { messageFrom } from './batch-api';
import { ExplanationView, PlanApi } from './plan-api';
import { FAILED, isTest } from './suggestions';

const GROUPS = [{ need: 'answer', title: 'Your answer may help' }, { need: 'record', title: 'Only the original record can tell' }] as const;

/** What the saved results mean and what can be done. Verity writes this itself. With AI, a person can also ask for the same facts in plainer words. */
@Component({
  selector: 'app-explanations',
  imports: [Doing, Icon],
  template: `
    @if (view(); as v) { @if (v.facts.length) {
      <section class="mt-12" aria-labelledby="explained">
        <h3 id="explained" class="text-xl font-bold">What this means, and what you can do</h3>
        <p class="mt-1 max-w-[70ch] text-muted">Every number was counted in your files. Verity can’t know why a value is missing or wrong, only that it is.</p>
        @for (g of groups(); track g.need) {
          <h4 class="mt-5 font-semibold">{{ g.title }}</h4>
          <ul class="mt-1 divide-y divide-line border-y border-line">@for (f of g.facts; track f.id) { <li class="py-3"><p class="wrap-anywhere">{{ f.says }}</p><p class="text-muted">{{ f.help }}</p></li> }</ul>
        }
        @if (rest().length) {
          <details class="mt-5"><summary class="min-h-11 cursor-pointer py-2 font-semibold">Nothing to do ({{ rest().length }})</summary>
            <ul class="divide-y divide-line border-y border-line">@for (f of rest(); track f.id) { <li class="py-3"><p class="wrap-anywhere">{{ f.says }}</p><p class="text-muted">{{ f.help }}</p></li> }</ul></details>
        }
        <div role="status">
          @if (v.words; as words) {
            <h4 class="mt-6 font-semibold">{{ test() ? 'Simulated wording' : 'In plainer words, by AI' }}</h4>
            @if (test()) { <p class="notice mt-2 bg-marker-tint"><app-icon name="alert" /><span>This comes from a test program. No AI was asked.</span></p> }
            @for (w of words; track $index) { <p class="mt-2 max-w-[70ch] wrap-anywhere">{{ w.text }}</p> }
            <p class="mt-2 text-sm text-muted">Verity checked the numbers and words against the list above. If something reads differently, the list is right.</p>
          }
          @if (v.failure) { <p class="mt-4">No other wording this time. {{ failed(v.failure) }} The list above is complete.</p> }
        </div>
        <div role="alert">@if (error()) { <p class="notice mt-3 bg-red-tint text-red"><app-icon name="alert" /><span>{{ error() }}</span></p> }</div>
        @if (v.available && !v.words) { <button class="btn btn-secondary mt-4 min-h-12 max-sm:w-full" [disabled]="asking()" (click)="ask(v.runId!)"><app-doing [busy]="asking()" now="Asking…">Say it in plainer words</app-doing></button> }
      </section>
    } }
  `,
})
export class Explanations {
  private readonly api = inject(PlanApi);
  private readonly gone = inject(DestroyRef);
  readonly batch = input.required<string>();
  /** Which result this is about. A new one is explained anew. */
  readonly result = input.required<string>();

  protected readonly view = signal<ExplanationView | null>(null);
  protected readonly asking = signal(false);
  protected readonly error = signal('');
  protected readonly test = computed(() => isTest(this.view()?.provider));
  protected readonly groups = computed(() => GROUPS.map((g) => ({ ...g, facts: this.view()!.facts.filter((f) => f.need === g.need) })).filter((g) => g.facts.length));
  /** Most of this stands elsewhere on the page too, so it stays folded. */
  protected readonly rest = computed(() => this.view()!.facts.filter((f) => f.need === 'nothing'));
  protected readonly failed = (why: string) => FAILED[why] ?? 'The AI couldn’t be reached.';

  constructor() {
    effect(() => { this.result(); const batch = this.batch(); untracked(() => void this.load(batch)); });
  }
  /** The numbers are on the page without this, so a failure leaves it out instead of worrying anyone. */
  private async load(batch: string) {
    this.view.set(await this.api.explanations(batch, this.gone).catch(() => null));
  }
  protected async ask(run: string) {
    this.asking.set(true);
    this.error.set('');
    try {
      this.view.set(await this.api.explain(this.batch(), run));
    } catch (e) {
      this.error.set(messageFrom(e));
    }
    this.asking.set(false);
  }
}
