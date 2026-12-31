import { DatePipe } from '@angular/common';
import { afterNextRender, Component, computed, DestroyRef, effect, ElementRef, inject, Injector, input, output, signal, untracked } from '@angular/core';
import { Decision as DecisionDialog } from '../ui/decision';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { DATASETS, listOf, messageFrom, num, Rule } from './batch-api';
import { Decision, OutputVersion, PlanAnswer, PlanApi, PlanState, PlanVersion, Question, Shown, SuggestionUse } from './plan-api';
import { Explanations } from './explanations';
import { Glimpse } from './glimpse';
import { OutputPanel } from './output-panel';
import { QuestionForm } from './question-form';
import { isTest, SuggestionsPanel, WARNING } from './suggestions';
import { NOTES, placing, readAs, rewriting, written } from './rules';

/** What can be wrong with the values of a column, as it was measured before cleaning. */
const PROBLEMS: Record<string, [one: string, more: string]> = {
  missing: ['is empty', 'are empty'], placeholders: ['only says that there’s nothing, like N/A', 'only say that there’s nothing, like N/A'], bad_format: ['isn’t in the usual form', 'aren’t in the usual form'],
  out_of_range: ['is impossible', 'are impossible'], unknown_category: ['isn’t one of the allowed words', 'aren’t one of the allowed words'], untidy: ['has characters nobody can see', 'have characters nobody can see'],
};
const DECIDED: Record<PlanAnswer, string> = { approved: 'Approved', rejected: 'Rejected', revision_requested: 'Another version requested' };

/**
 * The conversation about one batch: what Verity can't know, what the person said, and the plan that follows from it.
 * Everything here is what the database holds, so it can be left and picked up again. The database also decides what is allowed.
 */
@Component({
  selector: 'app-plan',
  imports: [DatePipe, DecisionDialog, Doing, Explanations, Glimpse, Icon, OutputPanel, QuestionForm, SuggestionsPanel],
  templateUrl: './plan-panel.html',
})
export class PlanPanel {
  private readonly api = inject(PlanApi);
  private readonly gone = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly batch = input.required<string>();
  /** The run's status as it was read last. A new one means that there may be something new to read here. */
  readonly status = input.required<string>();
  /** Something was handed over or decided here, so the page around this should look again. */
  readonly changed = output();

  protected readonly state = signal<PlanState | null>(null);
  protected readonly loadError = signal('');
  protected readonly error = signal('');
  /** What is being saved, or ''. */
  protected readonly doing = signal<'' | 'answer' | 'submit' | PlanAnswer>('');
  protected readonly busy = computed(() => !!this.doing());
  /** The question that was opened by hand. Otherwise it's the first one without an answer. */
  private readonly chosen = signal<string | null>(null);
  protected readonly num = num;
  protected readonly isTest = isTest;
  protected readonly warning = (kind: string) => WARNING[kind] ?? 'Unusual';
  protected readonly percent = (n: number) => Math.round(n * 100);
  protected readonly became = { used: 'You gave this answer.', changed: 'You answered differently, and only your answer counts.', unanswered: 'Not answered, so it isn’t used.' };
  protected readonly decided = DECIDED;
  protected readonly list = listOf;
  /** Answers that are the same as a suggestion that was only a guess. They stay marked for as long as this plan is shown, also after it was approved. */
  protected readonly guesses = computed(() => this.asking() ? [] : (this.plan()?.plan.suggested ?? []).flatMap((s) => s.answers.filter((a) => a.outcome === 'used' && a.alike?.length)));
  protected readonly guessed = computed(() => listOf([...new Set(this.guesses().map((g) => g.key.replace(/^(.*?)\.(.*?):.*$/s, '$2 in $1')))]));

  protected readonly questions = computed(() => this.state()?.questions ?? []);
  protected readonly answered = computed(() => this.questions().filter((q) => q.answers.length).length);
  /** Required ones that still need an answer. */
  protected readonly needed = computed(() => this.questions().filter((q) => q.required && !q.answers.length).length);
  protected readonly asking = computed(() => this.state()?.status === 'awaiting_answers');
  protected readonly open = computed(() => this.chosen() ?? (this.asking() ? this.questions().find((q) => !q.answers.length)?.id : undefined) ?? null);
  protected readonly plan = computed(() => this.state()?.plan ?? null);
  protected readonly toDecide = computed(() => this.state()?.status === 'awaiting_approval');
  /** The cleaned result that waits for a decision. */
  protected readonly output = computed(() => this.state()?.status === 'awaiting_output_review' ? this.state()!.outputs.find((o) => o.manifest) ?? null : null);
  /** Why the questions are open again. */
  protected readonly sentBack = computed(() => { const [v, o] = [this.state()?.versions[0], this.state()?.outputs?.[0]]; const d = o && o.planVersion === v?.version ? o.decision : v?.decision; return this.asking() && d?.decision === 'revision_requested' ? d.comment : null; });

  protected readonly rules = computed(() => this.plan()?.plan.rules ?? []);
  protected readonly rows = computed(() => DATASETS.flatMap((d) => { const n = this.plan()?.facts.rows[d]; return n === undefined ? [] : [{ name: d, count: n }]; }));
  /** What the plan rewrites, with an example each. */
  protected readonly rewrites = computed(() => this.rules().filter((r) => r.becomes || r.formats || rewriting(r) || r.op === 'tidy_text').map((r) => ({
    id: r.id, loses: r.loses, where: `${r.dataset}, ${r.column}`, count: r.expected ?? 0, from: r.becomes ? r.values! : r.formats?.map(written) ?? [rewriting(r)?.from ?? 'characters nobody can see'], to: r.becomes ?? rewriting(r)?.to ?? (r.op === 'tidy_text' ? 'nothing, or an ordinary space' : null) ?? '2020-04-03', date: !r.becomes,
    who: r.origin === 'person' ? 'Your answer' : r.origin === 'approved' ? 'Your approved list' : r.origin === 'system' ? 'Verity’s fixed rule' : 'Suggested by a model',
  })));
  private readonly others = computed(() => this.rules().filter((r) => !r.becomes && !r.formats && !rewriting(r) && !placing(r) && r.op !== 'tidy_text'));
  /** What was measured in every column before cleaning. Null for an older plan, which doesn’t say. */
  protected readonly found = computed(() => { const f = this.plan()?.facts.found; return f ? DATASETS.flatMap((name) => Object.entries(f[name] ?? {}).map(([column, n]) => ({ id: `${name}.${column}`, where: `${name}, ${column}`,
    problems: Object.entries(n).map(([what, count]) => `${num(count)} ${PROBLEMS[what]?.[count === 1 ? 0 : 1] ?? what}`) }))) : null; });
  protected readonly removed = computed(() => this.others().filter((r) => r.expected).map((r) => ({ id: r.id, text: `${r.dataset}: ${r.detects}`, does: r.does, count: r.expected! })));
  /** Files that aren't a CSV with Verity's own columns: how each was read, and where every column comes from. */
  protected readonly placed = computed(() => DATASETS.flatMap((name) => { const f = this.plan()?.plan.formats?.[name]; return f ? [{
    name, read: readAs({ formats: [{ ...f, columns: f.columns.length }] }), unused: listOf(f.unused.map((c) => `“${c}”`)), columns: this.rules().filter((r) => r.dataset === name && placing(r)),
    seen: this.plan()?.facts.reading?.[name],
  }] : []; }));
  protected readonly notesOf = (s: Shown) => Object.entries(NOTES).filter(([note]) => s.notes[note]).map(([note, says]) => ({ note, says, count: num(s.notes[note]), rows: s.odd.filter((o) => o.note === note) }));
  /** Which columns are which is settled first, because the questions about values follow from it. */
  protected readonly columnsFirst = computed(() => this.asking() && this.questions().every((q) => ['format', 'column'].includes(q.body.subject)));
  protected readonly formatsFirst = computed(() => this.columnsFirst() && this.questions().every((q) => q.body.subject === 'format'));
  protected readonly unmet = computed(() => this.others().filter((r) => !r.expected));

  constructor() {
    effect(() => { this.status(); untracked(() => void this.load()); });
  }

  protected async load() {
    try {
      this.state.set(await this.api.get(this.batch(), this.gone));
      this.loadError.set('');
    } catch (e) {
      this.loadError.set(messageFrom(e));
    }
  }

  /** The rules that came from this answer, so it's clear what a change would touch. */
  protected affects = (q: Question) => q.body.subject === 'column' ? this.rules().filter((r) => r.origin === 'person' && r.dataset === q.body.dataset && r.column === q.body.column && (placing(r) || r.op === 'convert_unit')).map((r) => r.id) : this.rules().filter((r) => r.origin === 'person' && r.dataset === q.body.dataset && r.column === q.body.column
    && (r.becomes ? q.body.found.some((f) => r.values?.includes(f.value)) : ['number', 'id'].includes(q.body.subject) ? r.op === (q.body.choices.some((c) => c.value === 'whole') ? 'read_whole' : q.body.choices.some((c) => c.value === 'tidy') ? 'tidy_id' : q.body.subject === 'id' ? 'take_id' : 'read_numbers') : r.formats?.some((f) => q.body.choices.some((c) => c.value === f)))).map((r) => r.id);
  protected toggle(q: Question) { this.chosen.set(this.open() === q.id ? '' : q.id); }

  protected answer = (q: Question, a: { decision: Decision; typed: string | null }) => this.send('answer', () => this.api.answer(this.batch(), q.id, a.decision, a.typed), () => {
    this.chosen.set(null);
    return this.open() ? `[data-question="${this.open()}"]` : '#hand-over';
  });
  /** The same answers as from the form, one after the other. If one is refused, those before it stay. */
  protected use = (uses: SuggestionUse[]) => this.send('answer', async () => {
    let state = this.state()!;
    for (const u of uses) state = await this.api.answer(this.batch(), u.question, u.decision, null);
    return state;
  }, () => '#suggestions');
  protected submit = () => this.send('submit', () => this.api.submit(this.batch(), this.state()!.runId!), () => '#conversation');
  protected decide = (decision: PlanAnswer, comment: string) => this.send(decision, () => this.api.decide(this.batch(), this.state()!.runId!, this.plan()!, decision, comment), () => '#conversation');

  protected decideOutput = (d: { decision: PlanAnswer; comment: string }) => this.send(d.decision, () => this.api.decideOutput(this.batch(), this.state()!.runId!, this.output()!, d.decision, d.comment), () => '#conversation');

  /** What was pressed is replaced by what comes next, so keyboard focus goes there. */
  private async send(name: '' | 'answer' | 'submit' | PlanAnswer, action: () => Promise<PlanState>, next: () => string) {
    if (this.busy()) return;
    this.doing.set(name);
    this.error.set('');
    const before = this.state()?.status;
    try {
      this.state.set(await action());
      if (this.state()!.status !== before) this.changed.emit();
      const target = next();
      afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>(target)?.focus(), { injector: this.injector });
    } catch (e) {
      this.error.set(messageFrom(e));
      void this.load(); // it may have been refused because something changed
    }
    this.doing.set('');
  }

  protected outputOf = (v: PlanVersion) => this.state()!.outputs?.find((o) => o.planVersion === v.version);
  protected outcome = (v: PlanVersion | OutputVersion) => !v.decision ? 'No decision' : `${DECIDED[v.decision.decision]}${v.decision.invalidatedBy ? `, then withdrawn because ${v.decision.invalidatedBy === 'answer_changed' ? 'an answer changed' : v.decision.invalidatedBy === 'output_returned' ? 'you asked for changes to its result' : 'the plan changed'}` : ''}`;
  protected made = (v: PlanVersion) => ({ first: 'no question was needed', answers: 'from your answers', repair: 'after a check failed' })[v.origin];
  protected title = (r: Rule) => r.becomes ? `${r.column}: ${r.values?.join(', ')} → ${r.becomes}` : r.formats ? `${r.column}: ${r.formats.join(', ')} → YYYY-MM-DD` : r.detects;
}
