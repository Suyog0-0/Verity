import { Component, computed, DestroyRef, inject, input, OnInit, output, signal } from '@angular/core';
import { Dataset, messageFrom, num } from './batch-api';
import { Kind, REASONS, ReviewApi, ReviewRows } from './review-api';

const KINDS: [kind: Kind | null, label: string][] = [[null, 'All'], ['unchanged', 'Unchanged'], ['changed', 'Changed'], ['set_aside', 'Set aside'], ['duplicate', 'Copy removed']];

/** Every received row of a cleaned result beside what became of it, 50 at a time. */
@Component({
  selector: 'app-rows',
  templateUrl: './rows.html',
  styleUrl: './rows.css',
})
export class Rows implements OnInit {
  private readonly api = inject(ReviewApi);
  private readonly gone = inject(DestroyRef);
  readonly batch = input.required<string>();
  readonly runId = input.required<string>();
  readonly datasets = input.required<Dataset[]>();
  /** Why one value was rewritten. */
  readonly reason = input.required<(dataset: Dataset, column: string, before: string, after: string) => string>();
  /** Starts without the values that nobody has to judge. The API leaves them out, so they aren't on this computer either. */
  readonly maskable = input(false);
  /** How many rows of each kind every file has, as the files are read. */
  readonly counted = output<Partial<Record<Dataset, ReviewRows['counts']>>>();
  readonly countFailed = output();

  protected readonly masked = signal(false);
  /** The next page of rows is on its way. The one before stays until it's here. */
  protected readonly turning = signal(false);
  protected readonly shown = signal<Dataset | null>(null);
  protected readonly rows = signal<ReviewRows | null>(null);
  protected readonly rowsError = signal('');
  protected readonly kind = signal<Kind | null>(null);
  private readonly counts = signal<Partial<Record<Dataset, ReviewRows['counts']>>>({});
  protected readonly labels = Object.fromEntries(KINDS) as Record<Kind, string>;
  protected readonly num = num;
  /** Every page that was asked for. The files of a finished run never change, so what is kept here can't go out of date. */
  private readonly kept = new Map<string, Promise<ReviewRows>>();
  private turn = 0;

  /** With values hidden, unchanged rows say nothing, so a file opens on its changed ones. */
  protected readonly start = computed(() => (this.maskable() ? 'changed' as const : null));
  protected readonly filters = computed(() => {
    const c = this.counts()[this.shown()!];
    return c ? KINDS.map(([kind, label]) => ({ kind, label, count: kind === null ? c.unchanged + c.changed + c.setAside + c.duplicate : kind === 'set_aside' ? c.setAside : c[kind] })) : [];
  });
  protected readonly pages = computed(() => Math.ceil((this.rows()?.total ?? 0) / (this.rows()?.pageSize ?? 1)));
  protected readonly range = computed(() => {
    const r = this.rows()!;
    return r.total ? `Rows ${num((r.page - 1) * r.pageSize + 1)} to ${num(Math.min(r.page * r.pageSize, r.total))} of ${num(r.total)}` : 'No rows of this kind';
  });
  protected readonly whyRow = (r: ReviewRows['rows'][number]) => r.kind === 'changed' ? this.rows()!.columns.flatMap((c, i) => r.before[i] === r.after![i] ? [] : [`${c}: ${this.reason()(this.shown()!, c, r.before[i], r.after![i])}`]).join('. ')
    : r.kind === 'duplicate' ? `${r.reason === 'same_after_cleaning' ? 'one record that was written in two ways' : 'an exact copy'}, ${r.proposed}` : r.kind === 'unchanged' ? ''
    : r.reason === 'unread' ? `${REASONS['unread']}. The original says: “${r.proposed}”` : `${r.column}: ${r.reason === 'bad_format' && r.column?.endsWith('_date') ? 'this date can’t be read with certainty, so it wasn’t guessed' : REASONS[r.reason!] ?? r.reason}${r.proposed ? `. The model suggested “${r.proposed}” but wasn’t sure, so it wasn’t used` : ''}`;

  /** The file in view comes first. The others follow once it's here, because the server compares every row to answer. */
  async ngOnInit() {
    this.masked.set(this.maskable());
    const [first, ...others] = this.datasets();
    if (!first) return;
    await this.open(first, this.start());
    if (this.rowsError()) this.countFailed.emit();
    for (const d of others) this.page(d, this.start(), 1).catch(() => this.countFailed.emit());
  }

  protected unmask() {
    this.masked.update((m) => !m);
    void this.open(this.shown()!, this.kind(), this.rows()?.page);
  }

  /** Asked for once. One that failed is forgotten, so it can be tried again. */
  private page(dataset: Dataset, show: Kind | null, page: number): Promise<ReviewRows> {
    const key = [dataset, show, page, this.masked()].join();
    if (!this.kept.has(key)) this.kept.set(key, this.fetch(dataset, show, page).catch((e) => { this.kept.delete(key); throw e; }));
    return this.kept.get(key)!;
  }

  /** Whoever points at Next, or just used it, probably wants the page after this one. */
  protected fetchNext() {
    const page = (this.rows()?.page ?? 0) + 1;
    if (page <= this.pages()) this.page(this.shown()!, this.kind(), page).catch(() => {}); // asked for again, and explained, when it's opened
  }

  /** However the number is written. One past the end means the last page, and anything else leaves the page as it is. */
  protected async goTo(box: HTMLInputElement) {
    const typed = box.value.replace(/[\s,.]/g, '');
    const page = /^\d+$/.test(typed) ? Math.min(Math.max(Number(typed), 1), this.pages()) : 0;
    if (page && page !== this.rows()?.page) await this.open(this.shown()!, this.kind(), page);
    box.value = `${this.rows()?.page ?? ''}`;
  }

  private async fetch(dataset: Dataset, show: Kind | null, page: number): Promise<ReviewRows> {
    const rows = await this.api.rows(this.batch(), this.runId(), dataset, show, page, this.masked(), this.gone);
    this.counts.update((c) => ({ ...c, [dataset]: rows.counts }));
    this.counted.emit(this.counts());
    return rows;
  }

  /** The old rows stay until the new ones are here, so the button that was pressed keeps the keyboard focus. */
  protected async open(dataset: Dataset, show: Kind | null = null, page = 1) {
    if (page < 1 || (page > 1 && page > this.pages())) return;
    const turn = ++this.turn; // a later choice may overtake this one
    if (dataset !== this.shown()) this.rows.set(null);
    this.shown.set(dataset);
    this.kind.set(show);
    this.rowsError.set('');
    this.turning.set(true);
    try {
      const rows = await this.page(dataset, show, page);
      if (turn !== this.turn) return;
      this.rows.set(rows);
      if (page > 1) this.fetchNext();
    } catch (e) {
      if (turn !== this.turn) return;
      this.rows.set(null);
      this.rowsError.set(messageFrom(e));
    }
    if (turn === this.turn) this.turning.set(false);
  }
}
