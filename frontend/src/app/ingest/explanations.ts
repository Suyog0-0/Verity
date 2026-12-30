import { Component, computed, DestroyRef, effect, inject, input, signal, untracked } from '@angular/core';
import { ExplanationView, PlanApi } from './plan-api';

const GROUPS = [{ need: 'answer', title: 'Your answer may help' }, { need: 'record', title: 'Only the original record can tell' }] as const;

/** What the saved results mean and what can be done. Verity writes this itself. No AI is asked. */
@Component({
  selector: 'app-explanations',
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
  protected readonly groups = computed(() => GROUPS.map((g) => ({ ...g, facts: this.view()!.facts.filter((f) => f.need === g.need) })).filter((g) => g.facts.length));
  /** Most of this stands elsewhere on the page too, so it stays folded. */
  protected readonly rest = computed(() => this.view()!.facts.filter((f) => f.need === 'nothing'));

  constructor() {
    effect(() => { this.result(); const batch = this.batch(); untracked(() => void this.load(batch)); });
  }
  /** The numbers are on the page without this, so a failure leaves it out instead of worrying anyone. */
  private async load(batch: string) {
    this.view.set(await this.api.explanations(batch, this.gone).catch(() => null));
  }
}
