import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, DestroyRef, effect, ElementRef, inject, input, OnInit, output, signal, viewChild } from '@angular/core';
import { Dialog } from '../ui/dialog';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { Dataset, DATASETS, listOf, messageFrom, num, OUTDATED, Report, Rule } from './batch-api';
import { Kind, Review, ReviewApi, ReviewRows } from './review-api';
import { marksFor, rowsPerMark, Tally } from '../ui/tally';
import { StatusChip } from './status-chip';

const REFRESH_MS = 4000;
const REASONS: Record<string, string> = {
  missing: 'a required value is missing', bad_format: 'a value can’t be read safely', out_of_range: 'a value is impossible',
  unknown_category: 'a value has no known meaning', duplicate_id: 'one reference has different details', wrong_order: 'dates are in the wrong order',
  orphan: 'the row it belongs to doesn’t exist', parent_set_aside: 'the row it belongs to was set aside', before_parent: 'the claim is older than its policy',
};
const KINDS: [kind: Kind | null, label: string][] = [[null, 'All'], ['unchanged', 'Unchanged'], ['changed', 'Changed'], ['set_aside', 'Set aside'], ['duplicate', 'Copy removed']];

/** What a value written in this date format looks like, so two date rules on one column aren't mixed up. */
const shaped = (format: string) => new RegExp(`^${format.replace('YYYY', '\\d{4}').replace(/DD|MM/g, '\\d{1,2}').replace('Mon', '[A-Za-z]{3}')}$`);

/** The checked result, the decision on it, and the load that follows an approval. */
@Component({
  selector: 'app-review',
  imports: [DatePipe, Dialog, Doing, Icon, NgTemplateOutlet, StatusChip, Tally],
  templateUrl: './review-panel.html',
  styleUrl: './review-panel.css',
})
export class ReviewPanel implements OnInit {
  private readonly api = inject(ReviewApi);
  private readonly gone = inject(DestroyRef);
  readonly batch = input.required<string>();
  readonly report = input.required<Report>();
  /** Every rule of the final frozen plan. */
  readonly rules = input.required<Rule[]>();
  /** The review, when it was already asked for. It isn't used if the preparation finished after it was sent. */
  readonly early = input<Promise<Review | null>>();
  /** Once every row is in, so the page around this can show that the batch is complete. */
  readonly loaded = output();
  /** Every change of the decision or its load, for the title of the page around this. */
  readonly stage = output<string>();
  /** What came of it, in a sentence for the top of that page. */
  readonly outcome = output<string>();
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  private timer?: ReturnType<typeof setTimeout>;

  protected readonly review = signal<Review | null>(null);
  protected readonly loadError = signal('');
  protected readonly error = signal('');
  /** Which button is at work, or ''. */
  protected readonly doing = signal<'' | 'approved' | 'rejected' | 'retry'>('');
  protected readonly busy = computed(() => !!this.doing());
  /** The next page of rows is on its way. The one before stays until it's here. */
  protected readonly turning = signal(false);
  protected readonly outdated = OUTDATED;
  protected readonly comment = signal('');
  protected readonly shown = signal<Dataset | null>(null);
  protected readonly rows = signal<ReviewRows | null>(null);
  protected readonly rowsError = signal('');
  protected readonly kind = signal<Kind | null>(null);
  protected readonly counts = signal<Partial<Record<Dataset, ReviewRows['counts']>>>({});
  protected readonly countFailed = signal(false);
  /** The report as an account: what arrived, less what was held back, is what can be loaded. */
  protected readonly lines = [{ key: 'received', label: 'Received', less: false, look: '' }, { key: 'set_aside', label: 'Set aside', less: true, look: 'aside' }, { key: 'duplicates', label: 'Copies removed', less: true, look: 'copy' }, { key: 'clean', label: 'Clean', less: false, look: 'clean' }] as const;
  protected readonly labels = Object.fromEntries(KINDS) as Record<Kind, string>;
  private readonly first: Partial<Record<Dataset, Promise<ReviewRows>>> = {};
  private turn = 0;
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
  protected readonly added = computed(() => DATASETS.flatMap((name) => {
    const n = this.load()?.counts?.[name];
    return n ? [`${num(n.added)} ${name}${n.alreadyThere ? ` (${num(n.alreadyThere)} more were already there)` : ''}`] : [];
  }));
  protected readonly ledger = computed(() => DATASETS.flatMap((name) => {
    const t = this.report().datasets[name];
    return t ? [{ name, ...t, why: Object.entries(t.reasons).sort((a, b) => b[1] - a[1]).map(([reason, count]) => ({ count, text: this.why(reason) })) }] : [];
  }));
  /** One line of marks per file, so the lines compare like bars. As many as stay clear at this width. shortcut: read once, listen for changes if people rotate mid-review. */
  private readonly most = innerWidth < 640 ? 60 : innerWidth < 1200 ? 100 : 200;
  protected readonly each = computed(() => rowsPerMark(Math.max(...this.ledger().map((d) => d.received)), this.most));
  protected readonly columns = computed(() => Math.max(this.most / 2, ...this.ledger().map((d) => [d.clean, d.set_aside, d.duplicates].reduce((sum, n) => sum + marksFor(n, this.each()), 0))));
  /** The most common reason, which the others are measured against. */
  protected readonly reasons = computed(() => Math.max(0, ...this.ledger().flatMap((d) => d.why.map((w) => w.count))));
  protected readonly included = computed(() => this.ledger().map((d) => d.name));
  protected readonly toLoad = computed(() => listOf(this.ledger().map((d) => `${num(d.clean)} ${d.name}`)));
  /** Counted by comparing the files, because the rules' own counts leave out removed spaces. */
  protected readonly changed = computed(() => {
    const all = this.included().map((d) => this.counts()[d]);
    if (all.some((c) => !c)) return this.countFailed() ? 'The changed values couldn’t be counted.' : 'Counting the changed values…';
    const [values, rows] = [all.reduce((sum, c) => sum + c!.changedValues, 0), all.reduce((sum, c) => sum + c!.changed, 0)];
    return values ? `${num(values)} ${values === 1 ? 'value' : 'values'} in ${num(rows)} ${rows === 1 ? 'row was' : 'rows were'} rewritten, counting removed spaces.` : 'No value was rewritten.';
  });
  protected readonly filters = computed(() => {
    const c = this.counts()[this.shown()!];
    return c ? KINDS.map(([kind, label]) => ({ kind, label, count: kind === null ? c.unchanged + c.changed + c.setAside + c.duplicate : kind === 'set_aside' ? c.setAside : c[kind] })) : [];
  });
  protected readonly pages = computed(() => Math.ceil((this.rows()?.total ?? 0) / (this.rows()?.pageSize ?? 1)));
  protected readonly range = computed(() => {
    const r = this.rows()!;
    return r.total ? `Rows ${num((r.page - 1) * r.pageSize + 1)} to ${num(Math.min(r.page * r.pageSize, r.total))} of ${num(r.total)}` : 'No rows of this kind';
  });
  protected readonly whyRow = (r: ReviewRows['rows'][number]) => r.kind === 'changed' ? this.rows()!.columns.flatMap((c, i) => r.before[i] === r.after![i] ? [] : [`${c}: ${this.reason(c, r.before[i], r.after![i])}`]).join('. ')
    : r.kind === 'duplicate' ? `an exact copy, ${r.proposed}` : r.kind === 'unchanged' ? ''
    : `${r.column}: ${r.reason === 'bad_format' && r.column?.endsWith('_date') ? 'this date can’t be read with certainty, so it wasn’t guessed' : this.why(r.reason!)}${r.proposed ? `. The model suggested “${r.proposed}” but wasn’t sure, so it wasn’t used` : ''}`;
  protected readonly prints = computed(() => {
    const p = this.report().provenance;
    return [...Object.entries(p.inputs).map(([name, hash]) => ({ name: `Uploaded ${name}`, hash })),
      ...Object.entries(p.outputs).map(([name, hash]) => ({ name, hash })), { name: `Cleaning plan, version ${p.planVersion}`, hash: p.planSha256 },
      { name: `Checks, version ${p.checksVersion}`, hash: p.checksSha256 }];
  });

  private readonly summary = computed(() => {
    const { received, clean, set_aside, duplicates } = this.report().totals;
    switch (this.state()) {
      case 'ready_for_review': return clean === received ? `All ${num(received)} rows are clean.` : `${num(clean)} of ${num(received)} rows are clean. Set aside: ${num(set_aside)}. Exact copies removed: ${num(duplicates)}.`;
      case 'result_rejected': return `You rejected this result: “${this.run()!.comment}”`;
      case 'load_failed': return this.load()!.message ?? '';
      case 'loaded': return `All ${num(clean)} clean rows are loaded`;
      default: return 'Approved. Either every row is loaded or none is.';
    }
  });

  /** Something here waits for this person, so the decision stays in reach. */
  protected readonly toDecide = computed(() => !!this.review()?.canDecide && ['ready_for_review', 'load_failed'].includes(this.state()));

  constructor() {
    this.gone.onDestroy(() => clearTimeout(this.timer));
    effect(() => {
      if (!this.review()) return;
      this.stage.emit(this.state() === 'result_rejected' ? 'rejected' : this.state());
      this.outcome.emit(this.summary());
    });
  }

  ngOnInit() {
    void this.refresh();
  }

  /** Asks again only while a load is on its way, and only while the page is being looked at. */
  protected async refresh() {
    clearTimeout(this.timer);
    if (this.gone.destroyed) return;
    if (!document.hidden) {
      try {
        const early = this.review() ? null : this.early();
        const review = early && (await early);
        this.show(review?.runs.some((r) => r.current && r.finishedAt) ? review : await this.api.get(this.batch(), this.gone));
        this.loadError.set('');
      } catch (e) {
        this.loadError.set(messageFrom(e));
        if (!this.review()) return this.outcome.emit('');
      }
    }
    if (['queued', 'loading'].includes(this.load()?.status ?? '')) this.timer = setTimeout(() => void this.refresh(), REFRESH_MS);
  }

  private show(review: Review) {
    const before = this.load()?.status;
    this.review.set(review);
    if (before && before !== 'loaded' && this.load()?.status === 'loaded') this.loaded.emit();
    if (this.run()) for (const d of this.included()) if (!this.counts()[d] && !this.countFailed()) this.firstPage(d).catch(() => this.countFailed.set(true));
    if (this.run() && !this.shown() && this.included().length) void this.open(this.included()[0]);
  }

  protected decide = (decision: 'approved' | 'rejected') => this.send(decision, () => this.api.decide(this.batch(), this.run()!, decision, this.comment()));
  protected retry = () => this.send('retry', () => this.api.retryLoad(this.batch(), this.run()!.revision));

  /** The buttons that were pressed are replaced, so keyboard focus moves to the heading. */
  private async send(name: 'approved' | 'rejected' | 'retry', action: () => Promise<Review>) {
    this.doing.set(name);
    this.error.set('');
    try {
      this.show(await action());
      void this.refresh();
    } catch (e) {
      this.error.set(messageFrom(e));
    } finally {
      this.doing.set('');
      this.heading().nativeElement.focus();
    }
  }

  /** Asked for once per file: it gives the counts, and it's the page that opens first. */
  private firstPage(dataset: Dataset): Promise<ReviewRows> {
    return this.first[dataset] ??= this.fetch(dataset, null, 1).catch((e) => { delete this.first[dataset]; throw e; });
  }

  private async fetch(dataset: Dataset, show: Kind | null, page: number): Promise<ReviewRows> {
    const rows = await this.api.rows(this.batch(), this.run()!.id, dataset, show, page, this.gone);
    this.counts.update((c) => ({ ...c, [dataset]: rows.counts }));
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
      const rows = await (show || page > 1 ? this.fetch(dataset, show, page) : this.firstPage(dataset));
      if (turn === this.turn) this.rows.set(rows);
    } catch (e) {
      if (turn !== this.turn) return;
      this.rows.set(null);
      this.rowsError.set(messageFrom(e));
    }
    if (turn === this.turn) this.turning.set(false);
  }

  protected title = (r: Rule) => r.becomes ? `${r.column}: ${r.values?.join(', ')} → ${r.becomes}` : r.formats ? `${r.column}: ${r.formats.join(', ')} → YYYY-MM-DD` : r.detects;
  /** The model's own words explain a spelling. For dates it's what the engine does: the model only recognised the formats. */
  protected explain = (r: Rule) => {
    const changed = this.report().changes.find((c) => c.id === r.id)?.changed ?? 0;
    return !r.becomes && !r.formats ? `${r.does}.`
      : `${r.formats && r.origin === 'person' ? 'Only the way a date is written changed, read the way you answered. A date that doesn’t exist that way was not corrected: its row was set aside with its original values' : r.formats ? 'Only the way a date is written changed, and only where it can be read one way. A date that could be read two ways, or that doesn’t exist, was not guessed or corrected: its row was set aside with its original values' : r.reason.replace(/\.$/, '')}. ${num(changed)} ${changed === 1 ? 'value' : 'values'}, ${r.origin === 'approved' ? `rule ${r.id}, ${r.formats ? r.reason + ', ' : ''}approved in advance for this file only, not suggested by the model` : r.origin === 'person' ? `rule ${r.id}, from your answer` : `suggested by the model with ${(r.confidence * 100).toFixed(0)}% confidence`}.`;
  };

  private reason(column: string, before: string, after: string): string {
    if (before.trim() === after) return 'spaces around the value were removed';
    const rule = this.report().changes.find((r) => r.dataset === this.shown() && r.column === column && (r.becomes ? r.becomes === after && r.values?.includes(before.trim()) : r.formats?.some((f) => shaped(f).test(before.trim()))));
    return !rule ? 'written in the standard form' : rule.formats ? `the same date, written as YYYY-MM-DD${rule.origin === 'approved' ? ` (rule ${rule.id}, ${rule.reason}, ${rule.severity} severity)` : ''}` : `${rule.reason.replace(/\.$/, '')} (${rule.origin === 'approved' ? 'approved in advance' : 'the model’s suggestion'}, ${rule.severity} severity)`;
  }
}
