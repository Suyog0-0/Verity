import { Component, computed, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { Icon, IconName } from '../ui/icon';
import { BatchApi, DATASETS, messageFrom, Preparation } from './batch-api';
import { StatusChip } from './status-chip';

const REFRESH_MS = 4000;
const FINAL = ['ready_for_review', 'failed', 'blocked', 'superseded'];
/** What a person needs to know about each stage, and the run statuses that belong to it. */
const STAGES = [
  { label: 'Check the files haven’t changed', statuses: ['verifying_inputs'] },
  { label: 'Measure the data and find problems', statuses: ['profiling'] },
  { label: 'Agree on cleaning rules, then freeze them', statuses: ['generating_rules', 'plan_frozen'] },
  { label: 'Clean a copy in an isolated sandbox', statuses: ['executing'] },
  { label: 'Check every row of the result', statuses: ['validating_outputs', 'repairing'] },
  { label: 'Save the result for review', statuses: ['storing'] },
];
const REASONS: Record<string, string> = {
  missing: 'a required value is missing', bad_format: 'a value can’t be read safely', out_of_range: 'a value is impossible',
  unknown_category: 'a value has no known meaning', duplicate_id: 'one reference has different details', wrong_order: 'dates are in the wrong order',
  orphan: 'the row it belongs to doesn’t exist', parent_set_aside: 'the row it belongs to was set aside', before_parent: 'the claim is older than its policy',
};
// Not Angular's number pipe: that would add 6 kB to the app's first load.
const num = (value: number) => value.toLocaleString('en');
type Mark = 'done' | 'now' | 'stopped' | 'later';
const MARKS: Record<Mark, [icon: IconName, tone: string, word: string]> = {
  done: ['valid', 'text-teal', 'Done'], now: ['busy', 'text-ink', 'In progress'], stopped: ['alert', 'text-red', 'Stopped here'], later: ['empty', 'text-edge', 'Not started'],
};

/** Shows only what the database recorded. There is no percentage, because nobody knows one. */
@Component({
  selector: 'app-preparation',
  imports: [Icon, StatusChip],
  templateUrl: './preparation-panel.html',
})
export class PreparationPanel implements OnInit {
  private readonly api = inject(BatchApi);
  readonly batch = input.required<string>();
  protected readonly run = signal<Preparation | null>(null);
  protected readonly error = signal('');
  protected readonly marks = MARKS;
  protected readonly num = num;
  private timer?: ReturnType<typeof setTimeout>;

  protected readonly final = computed(() => FINAL.includes(this.run()?.status ?? ''));
  protected readonly chip = computed(() => { const s = this.run()!.status; return s === 'queued' || this.final() ? s : 'running'; });
  protected readonly stages = computed(() => {
    const run = this.run()!;
    const steps = run.steps.filter((s) => s.attempt === run.attempt);
    const last = steps.at(-1)?.status ?? '';
    const current = run.status === 'queued' ? -1 : STAGES.findIndex((s) => s.statuses.includes(last));
    return STAGES.map(({ label, statuses }, i) => {
      const mark: Mark = run.status === 'ready_for_review' || i < current ? 'done' : i > current ? 'later' : this.final() ? 'stopped' : 'now';
      const facts = [...steps].reverse().find((s) => statuses.includes(s.status) && s.facts)?.facts;
      return { label, mark, note: mark === 'later' || !facts ? '' : this.note(facts) };
    });
  });
  protected readonly repairs = computed(() => this.run()!.steps.filter((s) => s.attempt === this.run()!.attempt && s.status === 'repairing').length);
  protected readonly ledger = computed(() => DATASETS.flatMap((name) => {
    const t = this.run()!.report?.datasets[name];
    return t ? [{ name, ...t, why: Object.entries(t.reasons).sort((a, b) => b[1] - a[1]).map(([reason, count]) => ({ count, text: REASONS[reason] ?? reason })) }] : [];
  }));
  protected readonly changed = computed(() => this.run()!.report!.changes.reduce((sum, c) => sum + c.changed, 0));

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.timer));
  }

  ngOnInit() {
    void this.refresh();
  }

  /** Asks again only while something can still change, and only while the page is being looked at. */
  protected async refresh() {
    clearTimeout(this.timer);
    if (!document.hidden) {
      try {
        this.run.set(await this.api.preparation(this.batch()));
        this.error.set('');
      } catch (e) {
        this.error.set(messageFrom(e));
        return;
      }
    }
    if (!this.final()) this.timer = setTimeout(() => void this.refresh(), REFRESH_MS);
  }

  private note(f: Record<string, number> & { model?: string }): string {
    const n = (value: number, word: string) => `${num(value)} ${word}${value === 1 ? '' : 's'}`;
    if ('problems' in f) return `${n(f['rows'], 'row')}, ${n(f['problems'], 'problem')} found`;
    if ('rules' in f) return `${n(f['rules'], 'rule')} frozen${f.model ? `, with ideas from ${f.model}` : ''}${f['refused'] ? `. ${n(f['refused'], 'idea')} not used` : ''}`;
    if ('checks' in f) return f['failed'] ? `${f['failed']} of ${n(f['checks'], 'check')} failed` : `All ${n(f['checks'], 'check')} passed`;
    return '';
  }
}
