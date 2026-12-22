import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, input, OnInit, output, signal, viewChild } from '@angular/core';
import { Dialog } from '../ui/dialog';
import { Icon } from '../ui/icon';
import { Dataset, DATASETS, listOf, messageFrom, num, Report, Rule } from './batch-api';
import { Review, ReviewApi, ReviewRows } from './review-api';
import { StatusChip } from './status-chip';

const REFRESH_MS = 4000;
const REASONS: Record<string, string> = {
  missing: 'a required value is missing', bad_format: 'a value can’t be read safely', out_of_range: 'a value is impossible',
  unknown_category: 'a value has no known meaning', duplicate_id: 'one reference has different details', wrong_order: 'dates are in the wrong order',
  orphan: 'the row it belongs to doesn’t exist', parent_set_aside: 'the row it belongs to was set aside', before_parent: 'the claim is older than its policy',
};

/** The checked result, the decision on it, and the load that follows an approval. */
@Component({
  selector: 'app-review',
  imports: [DatePipe, Dialog, Icon, StatusChip],
  templateUrl: './review-panel.html',
  styleUrl: './review-panel.css',
})
export class ReviewPanel implements OnInit {
  private readonly api = inject(ReviewApi);
  readonly batch = input.required<string>();
  readonly report = input.required<Report>();
  /** Once every row is in, so the page around this can show that the batch is complete. */
  readonly loaded = output();
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  private timer?: ReturnType<typeof setTimeout>;

  protected readonly review = signal<Review | null>(null);
  protected readonly loadError = signal('');
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected readonly comment = signal('');
  protected readonly shown = signal<Dataset | null>(null);
  protected readonly rows = signal<ReviewRows | null>(null);
  protected readonly rowsError = signal('');
  protected readonly num = num;
  private readonly why = (reason: string) => REASONS[reason] ?? reason;

  protected readonly run = computed(() => this.review()?.runs.find((r) => r.current));
  protected readonly load = computed(() => this.run()?.loads[0]);
  /** One word for the status chip: a decision first, then how its load is going. */
  protected readonly state = computed(() => {
    const load = this.load()?.status;
    return !this.run()?.decision ? 'ready_for_review' : this.run()!.decision === 'rejected' ? 'result_rejected'
      : load === 'loaded' || load === 'loading' ? load : load === 'failed' ? 'load_failed' : 'approved';
  });
  protected readonly counts = computed(() => DATASETS.flatMap((name) => {
    const n = this.load()?.counts?.[name];
    return n ? [`${num(n.added)} ${name}${n.alreadyThere ? ` (${num(n.alreadyThere)} more were already there)` : ''}`] : [];
  }));
  protected readonly ledger = computed(() => DATASETS.flatMap((name) => {
    const t = this.report().datasets[name];
    return t ? [{ name, ...t, why: Object.entries(t.reasons).sort((a, b) => b[1] - a[1]).map(([reason, count]) => ({ count, text: this.why(reason) })) }] : [];
  }));
  protected readonly included = computed(() => this.ledger().map((d) => d.name));
  protected readonly toLoad = computed(() => listOf(this.ledger().map((d) => `${num(d.clean)} ${d.name}`)));
  protected readonly changed = computed(() => this.report().changes.reduce((sum, c) => sum + c.changed, 0));
  /** One line per rewritten value, with the rule that did it. */
  protected readonly cells = computed(() => {
    const rows = this.rows();
    return rows?.changed.flatMap((r) => rows.columns.flatMap((column, i) => r.before[i] === r.after[i] ? []
      : [{ row: r.row, id: r.after[0], column, before: r.before[i], after: r.after[i], why: this.reason(column, r.before[i], r.after[i]) }])) ?? [];
  });
  protected readonly setAside = computed(() => {
    const t = this.report().datasets[this.shown()!];
    return t ? t.set_aside + t.duplicates : 0;
  });
  protected readonly whySetAside = (a: ReviewRows['setAside'][number]) => a.reason === 'exact_duplicate' ? `an exact copy, ${a.proposed}`
    : `${a.column}: ${this.why(a.reason)}${a.proposed ? `. The model suggested “${a.proposed}” but wasn’t sure, so it wasn’t used` : ''}`;
  protected readonly prints = computed(() => {
    const p = this.report().provenance;
    return [...Object.entries(p.inputs).map(([name, hash]) => ({ name: `Uploaded ${name}`, hash })),
      ...Object.entries(p.outputs).map(([name, hash]) => ({ name, hash })), { name: `Cleaning plan, version ${p.planVersion}`, hash: p.planSha256 },
      { name: `Checks, version ${p.checksVersion}`, hash: p.checksSha256 }];
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
  }

  ngOnInit() {
    void this.refresh();
  }

  /** Asks again only while a load is on its way, and only while the page is being looked at. */
  protected async refresh() {
    clearTimeout(this.timer);
    if (!document.hidden) {
      try {
        this.show(await this.api.get(this.batch()));
        this.loadError.set('');
      } catch (e) {
        this.loadError.set(messageFrom(e));
        return;
      }
    }
    if (['queued', 'loading'].includes(this.load()?.status ?? '')) this.timer = setTimeout(() => void this.refresh(), REFRESH_MS);
  }

  private show(review: Review) {
    const before = this.load()?.status;
    this.review.set(review);
    if (before && before !== 'loaded' && this.load()?.status === 'loaded') this.loaded.emit();
  }

  protected decide = (decision: 'approved' | 'rejected') => this.send(() => this.api.decide(this.batch(), this.run()!, decision, this.comment()));
  protected retry = () => this.send(() => this.api.retryLoad(this.batch(), this.run()!.revision));

  /** The buttons that were pressed are replaced, so keyboard focus moves to the heading. */
  private async send(action: () => Promise<Review>) {
    this.busy.set(true);
    this.error.set('');
    try {
      this.show(await action());
      void this.refresh();
    } catch (e) {
      this.error.set(messageFrom(e));
    } finally {
      this.busy.set(false);
      this.heading().nativeElement.focus();
    }
  }

  protected async open(dataset: Dataset) {
    this.shown.set(dataset);
    this.rows.set(null);
    this.rowsError.set('');
    try {
      const rows = await this.api.rows(this.batch(), this.run()!.id, dataset);
      if (this.shown() === dataset) this.rows.set(rows); // a later choice may have overtaken this one
    } catch (e) {
      if (this.shown() === dataset) this.rowsError.set(messageFrom(e));
    }
  }

  protected describe = (r: Rule) => r.becomes ? `${r.values?.join(', ')} → ${r.becomes}` : `${r.formats?.join(', ')} → YYYY-MM-DD`;

  private reason(column: string, before: string, after: string): string {
    if (before.trim() === after) return 'spaces around the value were removed';
    const rule = this.report().changes.find((r) => r.dataset === this.shown() && r.column === column && (r.becomes ? r.becomes === after && r.values?.includes(before.trim()) : !!r.formats));
    return rule?.reason ?? 'written in the standard form';
  }
}
