import { Component, computed, input, output } from '@angular/core';
import { Decision } from '../ui/decision';
import { Doing } from '../ui/doing';
import { Dataset, DATASETS, num } from './batch-api';
import { Explanations } from './explanations';
import { OutputVersion, PlanAnswer, PlanState } from './plan-api';
import { REASONS } from './review-api';
import { Rows } from './rows';
import { rewriting, tidy, whyExact, whySame } from './rules';

/** What came out of the cleaning, for the second approval. Every number was counted in the stored files that the decision is about. */
@Component({
  selector: 'app-output',
  imports: [Decision, Doing, Explanations, Rows],
  templateUrl: './output-panel.html',
})
export class OutputPanel {
  readonly batch = input.required<string>();
  readonly state = input.required<PlanState>();
  readonly output = input.required<OutputVersion>();
  /** The decision that is being saved, or ''. */
  readonly doing = input('');
  readonly decide = output<{ decision: PlanAnswer; comment: string }>();
  protected readonly num = num;

  protected readonly manifest = computed(() => this.output().manifest!);
  protected readonly files = computed(() => DATASETS.flatMap((name) => { const t = this.manifest().totals[name]; return t ? [{ name, ...t }] : []; }));
  protected readonly datasets = computed(() => this.files().map((f) => f.name));
  private readonly rules = computed(() => this.state().plan?.plan.rules ?? []);
  protected readonly rewritten = computed(() => this.rules().filter((r) => r.becomes || r.formats || rewriting(r) || r.op === 'tidy_text').map((r) => ({
    id: r.id, where: `${r.dataset}, ${r.column}`, what: r.op === 'tidy_text' ? 'characters nobody can see were removed' : rewriting(r) ? `${rewriting(r)!.from} → ${rewriting(r)!.to}` : r.becomes ? `${r.values!.join(', ')} → ${r.becomes}` : `${r.formats!.join(', ')} → YYYY-MM-DD`, count: this.manifest().changes[r.id] ?? 0,
  })));
  protected readonly heldBack = computed(() => this.files().flatMap((f) => Object.entries(f.reasons).sort((a, b) => b[1] - a[1]).map(([reason, count]) => ({ name: f.name, count, text: REASONS[reason] ?? reason }))));
  /** Things that are allowed, but that a person should know before deciding. */
  protected readonly unusual = computed(() => [
    ...DATASETS.flatMap((name) => Object.entries(this.manifest().empty[name] ?? {}).map(([column, count]) => ({ name, text: `${column}: ${num(count)} clean ${count === 1 ? 'row has' : 'rows have'} no value` }))),
    ...(this.state().plan?.facts.warnings ?? []).map((w) => ({ name: w.dataset, text: `${w.column}: ${num(w.count)} ${w.what}` })),
  ]);

  protected readonly reason = (dataset: Dataset, column: string, before: string, after: string) => {
    const same = whySame(before, after);
    if (same) return same;
    const exact = whyExact(this.rules(), dataset, column);
    if (exact) return exact;
    const rule = this.rules().find((r) => r.dataset === dataset && r.column === column && (r.becomes ? r.becomes === after && r.values?.includes(tidy(before)) : r.formats));
    return !rule ? 'written in the standard form' : `${rule.formats ? 'the same date, written as YYYY-MM-DD' : `“${before.trim()}” becomes ${after}`}${rule.origin === 'person' ? ', from your answer' : ''} (rule ${rule.id})`;
  };
}
