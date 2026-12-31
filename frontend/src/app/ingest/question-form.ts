import { Component, computed, inject, input, linkedSignal, output, signal, untracked } from '@angular/core';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { messageFrom } from './batch-api';
import { Glimpse } from './glimpse';
import { Decision, PlanApi, Question, Reading } from './plan-api';

const ASIDE = 'set_aside'; // the choice that means "don't change it"

/** One question: choose, or say it in your own words and check how Verity reads that before it is saved. */
@Component({
  selector: 'app-question-form',
  imports: [Doing, Glimpse, Icon],
  template: `
    <p class="max-w-[70ch]">{{ body().why }}</p>
    <form class="mt-4" (submit)="$event.preventDefault(); save()">
      <fieldset [disabled]="busy()">
        <legend class="mb-2 font-semibold">{{ many() ? 'Tick every one that applies' : 'Choose one' }}</legend>
        <div class="grid gap-2 sm:grid-cols-2">
          @for (c of body().choices; track c.value) {
            <label class="flex min-h-12 cursor-pointer items-center gap-3 rounded-control border border-edge bg-white px-3.5 py-2 hover:border-ink has-checked:border-ink has-checked:bg-canvas has-checked:inset-ring has-checked:inset-ring-ink">
              <input class="size-4.5 shrink-0 accent-deep" [type]="many() ? 'checkbox' : 'radio'" [name]="q().id" [checked]="picked().includes(c.value)" (change)="pick(c.value, $any($event.target).checked)" />
              <span class="min-w-0 grow wrap-anywhere"><span class="font-medium">{{ c.label }}</span>@if (c.detail) { <span class="block text-sm text-muted">{{ c.detail }}</span> }
                @if (c.preview; as p) { <app-glimpse class="mt-2 block" [names]="p.names" [rows]="p.rows" [more]="p.more" /> }</span>
              @if (c.suggested) { <span class="shrink-0 text-xs font-semibold text-teal-deep">{{ body().subject === 'date' && !many() ? 'Fits the other dates' : 'Looks likely' }}</span> }
            </label>
          }
        </div>
      </fieldset>
      <p class="mt-3 max-w-[70ch] text-muted">{{ body().effect }}</p>
      <button class="btn btn-primary mt-4 max-sm:w-full" [disabled]="busy() || (!many() && !picked().length)"><app-doing [busy]="busy()" now="Saving…">{{ many() && !picked().length ? 'None of these' : 'Save answer' }}</app-doing></button>
    </form>

    <details class="mt-5 border-t border-line" [open]="!!typed()">
      <summary>Answer in your own words</summary>
      <form class="pb-3" (submit)="$event.preventDefault(); check()">
        <label class="block text-muted" [for]="'typed-' + q().id">For example: “{{ example() }}”. Fixed rules in Verity read it, not an AI model.</label>
        <div class="mt-2 flex flex-wrap gap-3"><input class="field min-w-0 grow basis-64 sm:max-w-xl" [id]="'typed-' + q().id" maxlength="500" autocomplete="off" [attr.aria-invalid]="reading() && !reading()!.decision" [attr.aria-describedby]="'read-' + q().id" [value]="typed()" (input)="typed.set($any($event.target).value); reading.set(null)" />
          <button class="btn btn-secondary" [disabled]="reads() || busy() || !typed().trim()"><app-doing [busy]="reads()" now="Reading…">Check my answer</app-doing></button></div>
        <div [id]="'read-' + q().id" role="status">
          @if (reading(); as r) {
            @if (r.decision) {
              <p class="mt-3"><span class="font-semibold">Verity reads this as:</span> {{ r.says }}</p>
              <button type="button" class="btn btn-primary mt-3 max-sm:w-full" [disabled]="busy()" (click)="answered.emit({ decision: r.decision!, typed: typed().trim() })">Yes, save this answer</button>
            } @else { <p class="notice mt-3 bg-red-tint text-red"><app-icon name="alert" /><span>{{ r.says }}</span></p> }
          }
        </div>
      </form>
    </details>
  `,
})
export class QuestionForm {
  private readonly api = inject(PlanApi);
  readonly batch = input.required<string>();
  readonly q = input.required<Question>();
  readonly busy = input(false);
  readonly answered = output<{ decision: Decision; typed: string | null }>();
  protected readonly body = computed(() => this.q().body);
  protected readonly many = computed(() => this.body().kind === 'multiple');
  /** Starts at the saved answer, and starts over only when a new one is saved. Nothing is ticked in advance: a likely answer is still a question. */
  protected readonly picked = linkedSignal({ source: () => `${this.q().id} ${this.q().answers[0]?.version}`, computation: () => untracked(() => this.saved()) });
  protected readonly typed = signal('');
  protected readonly reading = signal<Reading | null>(null);
  protected readonly reads = signal(false);
  protected readonly example = computed(() => {
    const { subject, found, choices, becomes } = this.body();
    if (!['spelling', 'date'].includes(subject)) return choices[0].label;
    return subject === 'spelling' ? `${found[0].value} means ${becomes ?? choices[0].value}` : this.many() ? 'all of them' : 'day first';
  });

  private saved(): string[] {
    const decision = this.q().answers[0]?.decision;
    if (!decision) return [];
    if ('choice' in decision) return [decision.choice];
    if ('formats' in decision) return decision.formats.length || this.many() ? decision.formats : [ASIDE];
    const { found, becomes } = this.body();
    return this.many() ? found.filter((f) => decision.map[f.value] === becomes).map((f) => f.value) : [decision.map[found[0].value] ?? ASIDE];
  }

  protected pick = (value: string, on: boolean) => this.picked.update((all) => (!this.many() ? [value] : on ? [...all, value] : all.filter((v) => v !== value)));

  protected save() {
    const { subject, found, becomes, choices } = this.body();
    const picked = this.picked();
    if (!this.many() && !picked.length) return;
    const decision: Decision = subject === 'date' ? { formats: choices.map((c) => c.value).filter((v) => v !== ASIDE && picked.includes(v)) }
      : subject !== 'spelling' ? { choice: picked[0] }
      : { map: Object.fromEntries(found.map((f) => [f.value, this.many() ? (picked.includes(f.value) ? becomes! : null) : picked[0] === ASIDE ? null : picked[0]])) };
    this.answered.emit({ decision, typed: null });
  }

  protected async check() {
    if (!this.typed().trim() || this.reads()) return;
    this.reads.set(true);
    try {
      this.reading.set(await this.api.read(this.batch(), this.q().id, this.typed().trim()));
    } catch (e) {
      this.reading.set({ decision: null, says: messageFrom(e) });
    }
    this.reads.set(false);
  }
}
