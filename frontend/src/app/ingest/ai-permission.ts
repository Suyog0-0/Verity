import { HttpClient } from '@angular/common/http';
import { afterNextRender, Component, computed, ElementRef, inject, Injector, input, model, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { firstValueFrom } from 'rxjs';
import { When } from '../activity/when';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { messageFrom } from './batch-api';

export interface AiPermission { notice: string; purpose: 'cleaning_plan' | 'ask' | 'explanation'; provider: string; model: string; text: string; allowedAt: string | null; /** For the model that is asked first. */ first: boolean; takenBackAt: string | null; /** It can be allowed now. */ open: boolean }

/** What one use of AI sends and to whom, in the words the API has for it, and this person's own yes. Without a text there is nothing to allow, and the use stays closed. */
@Component({
  selector: 'app-ai-permission',
  imports: [Doing, Icon, When],
  template: `
    @if (all()) {
      @for (n of mine(); track n.notice) {
        <div class="mt-4 max-w-[70ch]">
          <p class="text-sm text-muted wrap-anywhere">Model: {{ n.model }}, at {{ n.provider }}</p>
          @if (n.allowedAt) {
            <details><summary class="min-h-11 cursor-pointer content-center font-semibold sm:pointer-fine:min-h-9"><span>You allowed this on <app-when [at]="n.allowedAt" /></span></summary><p class="whitespace-pre-line text-muted">{{ n.text }}</p></details>
          } @else {
            @if (n.takenBackAt) { <p tabindex="-1" class="font-semibold outline-none">You took this back on <app-when [at]="n.takenBackAt" /></p> }
            <p class="whitespace-pre-line text-muted">{{ n.text }}</p>
            @if (n.open) { <button type="button" class="btn btn-secondary mt-4 min-h-12 max-sm:w-full" [attr.aria-disabled]="busy() || null" (click)="allow(n)"><app-doing [busy]="busy()" now="Saving…">Allow this</app-doing></button> }
          }
        </div>
      } @empty { <p class="mt-2 text-muted">This can’t be used yet, because there is no text that says what would be sent.</p> }
      @if (given()) { <button type="button" class="link min-h-11 cursor-pointer" [attr.aria-disabled]="busy() || null" (click)="takeBack()">Take this back</button> }
    }
    <div role="status">@if (said()) { <p class="mt-2">{{ said() }}</p> }</div>
    <div role="alert">@if (error()) { <p class="notice mt-3 bg-red-tint text-red"><app-icon name="alert" /><span>{{ error() }}</span></p> }</div>
  `,
})
export class AiPermissionPanel {
  private readonly http = inject(HttpClient);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  readonly purpose = input.required<AiPermission['purpose']>();
  /** This person allowed the first model of this use. The API checks it again for every call. */
  readonly allowed = model(false);

  protected readonly all = signal<AiPermission[] | null>(null);
  protected readonly mine = computed(() => this.all()?.filter((n) => n.purpose === this.purpose()) ?? []);
  protected readonly given = computed(() => this.mine().some((n) => n.allowedAt));
  protected readonly busy = signal(false);
  protected readonly said = signal('');
  protected readonly error = signal('');

  constructor() {
    void this.change(() => this.http.get<AiPermission[]>('/api/ai/permissions'), '');
  }

  protected allow = (n: AiPermission) => this.change(() => this.http.put<AiPermission[]>(`/api/ai/permissions/${n.notice}`, {}), 'Allowed. Nothing has been sent yet.');
  protected takeBack = () => this.change(() => this.http.delete<AiPermission[]>(`/api/ai/permissions/${this.purpose()}`), 'Taken back. Nothing more is sent.');

  private async change(call: () => ReturnType<typeof this.http.get<AiPermission[]>>, done: string) {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.said.set('');
    try {
      this.all.set(await firstValueFrom(call()));
      this.allowed.set(this.mine().some((n) => n.first && n.allowedAt));
      this.said.set(done);
      // The button that was pressed vanishes
      if (done && this.host.nativeElement.contains(document.activeElement)) afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('summary, p[tabindex], button')?.focus(), { injector: this.injector });
    } catch (e) {
      this.error.set(messageFrom(e));
    }
    this.busy.set(false);
  }
}

const USES: Record<AiPermission['purpose'], string> = { cleaning_plan: 'Suggestions for cleaning', ask: 'Ask', explanation: 'Explanations' };

/** Every use this person allowed or took back, in one place that is always there: a batch asks for its own only while it has open questions. Without either nothing is shown. */
@Component({
  selector: 'app-ai-allowed',
  imports: [AiPermissionPanel],
  template: `
    @if (uses().length) {
      <section class="mt-10" aria-labelledby="ai"><h2 id="ai" class="display text-4xl leading-none!">What you allowed AI</h2>
        @for (u of uses(); track u) { <h3 class="mt-6 text-xl font-bold">{{ names[u] }}</h3><app-ai-permission [purpose]="u" /> }
      </section>
    }
    @if (error()) { <p role="alert" class="mt-10 text-muted">What you allowed AI couldn’t be read. {{ error() }}</p> }
  `,
})
export class AiAllowed {
  protected readonly names = USES;
  protected readonly uses = signal<AiPermission['purpose'][]>([]);
  protected readonly error = signal('');

  constructor() {
    inject(HttpClient).get<AiPermission[]>('/api/ai/permissions').pipe(takeUntilDestroyed()).subscribe({
      next: (all) => this.uses.set([...new Set(all.filter((n) => n.allowedAt || n.takenBackAt).map((n) => n.purpose))]),
      error: (e) => this.error.set(messageFrom(e)),
    });
  }
}
