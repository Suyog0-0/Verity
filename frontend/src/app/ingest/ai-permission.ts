import { HttpClient } from '@angular/common/http';
import { afterNextRender, Component, computed, ElementRef, inject, Injector, input, model, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { When } from '../activity/when';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { messageFrom } from './batch-api';

export interface AiPermission { notice: string; purpose: 'cleaning_plan' | 'ask' | 'explanation'; provider: string; model: string; text: string; allowedAt: string | null }

/** What one use of AI sends and to whom, in the words the API has for it, and this person's own yes. Without a text there is nothing to allow, and the use stays closed. */
@Component({
  selector: 'app-ai-permission',
  imports: [Doing, Icon, When],
  template: `
    @if (all()) {
      @for (n of mine(); track n.notice) {
        <div class="mt-4 max-w-[70ch]">
          @if (n.allowedAt) {
            <details><summary class="min-h-11 cursor-pointer content-center font-semibold sm:pointer-fine:min-h-9"><span>You allowed this on <app-when [at]="n.allowedAt" /></span></summary><p class="whitespace-pre-line text-muted">{{ n.text }}</p></details>
          } @else {
            <p class="whitespace-pre-line text-muted">{{ n.text }}</p>
            <button type="button" class="btn btn-secondary mt-4 min-h-12 max-sm:w-full" [attr.aria-disabled]="busy() || null" (click)="allow(n)"><app-doing [busy]="busy()" now="Saving…">Allow this</app-doing></button>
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
      this.allowed.set(this.given());
      this.said.set(done);
      // The button that was pressed vanishes
      if (done && this.host.nativeElement.contains(document.activeElement)) afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('summary, button')?.focus(), { injector: this.injector });
    } catch (e) {
      this.error.set(messageFrom(e));
    }
    this.busy.set(false);
  }
}
