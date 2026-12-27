import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, DestroyRef, effect, ElementRef, inject, input, OnInit, output, signal, viewChild } from '@angular/core';
import { Decision } from '../ui/decision';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { Dataset, DATASETS, listOf, messageFrom, num, OUTDATED, Report, Rule } from './batch-api';
import { Explanations } from './explanations';
import { REASONS, Review, ReviewApi, ReviewRows } from './review-api';
import { Rows } from './rows';
import { rewriting, whyExact } from './rules';
import { marksFor, rowsPerMark, Tally } from '../ui/tally';
import { StatusChip } from './status-chip';

const REFRESH_MS = 4000;

/** What a value written in this date format looks like, so two date rules on one column aren't mixed up. */
const shaped = (format: string) => new RegExp(`^${format.replace('YYYY', '\\d{4}').replace(/DD|MM/g, '\\d{1,2}').replace('Mon', '[A-Za-z]{3}')}$`);

/** The checked result, the decision on it, and the load that follows an approval. */
@Component({
  selector: 'app-review',
  imports: [DatePipe, Decision, Doing, Explanations, Icon, NgTemplateOutlet, Rows, StatusChip, Tally],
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
  protected readonly outdated = OUTDATED;
  protected readonly counts = signal<Partial<Record<Dataset, ReviewRows['counts']>>>({});
  protected readonly countFailed = signal(false);
  /** The report as an account: what arrived, less what was held back, is what can be loaded. */
  protected readonly lines = [{ key: 'received', label: 'Received', less: false, look: '' }, { key: 'set_aside', label: 'Set aside', less: true, look: 'aside' }, { key: 'duplicates', label: 'Copies removed', less: true, look: 'copy' }, { key: 'clean', label: 'Clean', less: false, look: 'clean' }] as const;
  protected readonly num = num;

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
    return t ? [{ name, ...t, why: Object.entries(t.reasons).sort((a, b) => b[1] - a[1]).map(([reason, count]) => ({ count, text: REASONS[reason] ?? reason })) }] : [];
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
  }

  protected decide = (decision: 'approved' | 'rejected', comment: string) => this.send(decision, () => this.api.decide(this.batch(), this.run()!, decision, comment));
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

  protected title = (r: Rule) => rewriting(r) ? `${r.column}: ${rewriting(r)!.from} → ${rewriting(r)!.to}` : r.becomes ? `${r.column}: ${r.values?.join(', ')} → ${r.becomes}` : r.formats ? `${r.column}: ${r.formats.join(', ')} → YYYY-MM-DD` : r.detects;
  /** The model's own words explain a spelling. For dates it's what the engine does: the model only recognised the formats. */
  protected explain = (r: Rule) => {
    const changed = this.report().changes.find((c) => c.id === r.id)?.changed ?? 0;
    return rewriting(r) ? `In this column: ${rewriting(r)!.how}. ${num(changed)} ${changed === 1 ? 'value' : 'values'}, rule ${r.id}, from your answer.` : !r.becomes && !r.formats ? `${r.does}.`
      : `${r.formats && r.origin === 'person' ? 'Only the way a date is written changed, read the way you answered. A date that doesn’t exist that way was not corrected: its row was set aside with its original values' : r.formats ? 'Only the way a date is written changed, and only where it can be read one way. A date that could be read two ways, or that doesn’t exist, was not guessed or corrected: its row was set aside with its original values' : r.reason.replace(/\.$/, '')}. ${num(changed)} ${changed === 1 ? 'value' : 'values'}, ${r.origin === 'approved' ? `rule ${r.id}, ${r.formats ? r.reason + ', ' : ''}approved in advance for this file only, not suggested by the model` : r.origin === 'person' ? `rule ${r.id}, from your answer` : `suggested by the model with ${(r.confidence * 100).toFixed(0)}% confidence`}.`;
  };

  /** Why one value was rewritten. */
  protected readonly reason = (dataset: Dataset, column: string, before: string, after: string): string => {
    if (before.trim() === after) return 'spaces around the value were removed';
    const exact = whyExact(this.report().changes, dataset, column);
    if (exact) return exact;
    const rule = this.report().changes.find((r) => r.dataset === dataset && r.column === column && (r.becomes ? r.becomes === after && r.values?.includes(before.trim()) : r.formats?.some((f) => shaped(f).test(before.trim()))));
    if (rule?.origin === 'person') return `${rule.formats ? 'the same date, written as YYYY-MM-DD' : `“${before.trim()}” becomes ${after}`}, from your answer (rule ${rule.id})`;
    return !rule ? 'written in the standard form' : rule.formats ? `the same date, written as YYYY-MM-DD${rule.origin === 'approved' ? ` (rule ${rule.id}, ${rule.reason}, ${rule.severity} severity)` : ''}` : `${rule.reason.replace(/\.$/, '')} (${rule.origin === 'approved' ? 'approved in advance' : 'the model’s suggestion'}, ${rule.severity} severity)`;
  };
}
