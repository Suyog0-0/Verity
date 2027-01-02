import { HttpClient } from '@angular/common/http';
import { DestroyRef, inject, Injectable } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { BatchApi, Dataset, Format, read, Rule } from './batch-api';

/** What each found value becomes (null: it stays, and its rows are set aside), how dates are read, or one of the choices as it was offered. */
export type Decision = { map: Record<string, string | null> } | { formats: string[] } | { choice: string };
export interface Question {
  id: string;
  required: boolean;
  body: {
    dataset: Dataset; column: string; count: number; subject: 'spelling' | 'date' | 'format' | 'column' | 'number' | 'id'; kind: 'single' | 'multiple'; becomes?: string;
    title: string; why: string; effect: string; found: { value: string; count: number }[];
    choices: { value: string; label: string; detail: string | null; suggested: boolean; preview?: { names: string[]; rows: string[][]; more: number } }[];
  };
  /** Newest first. The first one counts. */
  answers: { version: number; decision: Decision; says: string; typed: string | null; answeredAt: string }[];
}
export type PlanAnswer = 'approved' | 'rejected' | 'revision_requested';
export interface PlanVersion {
  version: number;
  hash: string;
  origin: 'first' | 'answers' | 'repair';
  createdAt: string;
  decision: { decision: PlanAnswer; comment: string | null; decidedAt: string; invalidatedBy: 'answer_changed' | 'new_plan' | 'output_returned' | null } | null;
}
/** What AI had suggested, as the worker wrote it into the plan. alike: columns with the same facts, so it was a guess. No rule comes from it: those come from the person's answers. */
export interface Planned {
  id: string;
  provider: string | null;
  model: string | null;
  answers: { key: string; answer: number | null; says: string; reason: string; confidence: number; evidence: string[]; alike?: string[]; outcome: 'used' | 'changed' | 'unanswered'; rules: string[] }[];
  notes: { kind: 'unclear' | 'warning'; dataset: Dataset; column: string; says: string; reason: string; evidence: string[] }[];
}
/** A cleaned result. Its fingerprint covers every file in it. */
export interface OutputVersion {
  planVersion: number;
  hash: string;
  createdAt: string;
  decision: PlanVersion['decision'];
  /** Only on the result of the newest plan. */
  manifest: {
    transformationVersion: string;
    totals: Partial<Record<Dataset, { received: number; clean: number; set_aside: number; duplicates: number; reasons: Record<string, number> }>>;
    /** Rewritten values for each rule. */
    changes: Record<string, number>;
    /** Clean rows without a value, for each column. */
    empty: Partial<Record<Dataset, Record<string, number>>>;
    checks: { check: string; passed: boolean }[];
    files: { name: string; sha256: string }[];
  } | null;
}
/** What the worker read from one file, before cleaning: its first rows, and up to three examples of every kind of row that didn't fit. */
export interface Shown {
  names: string[];
  more: number;
  records: number;
  full: number;
  /** Lines above the names of the columns, which hold no data. */
  above: number;
  named: boolean;
  sample: string[][];
  notes: Record<string, number>;
  odd: { line: number; note: string; raw: string; values: string[] }[];
}
export interface PlanState {
  runId: string | null;
  status: string | null;
  canDecide: boolean;
  canAnswer: boolean;
  questions: Question[];
  /** The newest version, whole. */
  plan: (PlanVersion & {
    plan: { rules: Rule[]; inputs: { dataset: Dataset; sha256: string }[]; formats?: Partial<Record<Dataset, Omit<Format, 'columns'> & { columns: string[]; unused: string[] }>>; suggested?: Planned[] };
    facts: { rows: Partial<Record<Dataset, number>>; warnings: { dataset: Dataset; column: string; what: string; count: number }[];
      /** How many values of each column have which problem, before cleaning. Not in plans from before 2027. */
      found?: Partial<Record<Dataset, Record<string, Record<string, number>>>>;
      /** What was read from a file that isn't a CSV with Verity's own columns. Not in plans from before 2027. */
      reading?: Partial<Record<Dataset, Shown>>;
      /** What no cleaning step can read, by its form: 9 is a digit, a and A are letters. */
      wanted?: { dataset: Dataset; column: string; shape: string; count: number }[] };
  }) | null;
  /** Newest first. */
  versions: PlanVersion[];
  /** Newest first. */
  outputs: OutputVersion[];
}
/** One answer that a suggestion would give. */
export interface SuggestionUse { question: string; decision: Decision }
export interface Suggestion {
  kind: 'answer' | 'meaning' | 'unclear' | 'warning';
  dataset: Dataset;
  field: string;
  from: string[];
  values: { value: string; means: string }[];
  ask: string | null;
  reason: string;
  /** From 0 to 1, by the model's own estimate. */
  confidence: number | null;
  /** Verity's measurements, not the model's words. */
  evidence: string[];
  uses: SuggestionUse[];
  unused: string[];
  warning: string | null;
  /** Why a person has to look before they use this column. null: Verity has no doubt of its own, which proves nothing. */
  check?: string | null;
  /** Columns the AI was told exactly the same about as the one it chose. */
  alike: string[] | null;
}
export interface Suggestions {
  /** False while AI is off or has no provider. */
  available: boolean;
  /** kept_back: the privacy filter left nothing that AI could be asked about. */
  status: 'none' | 'working' | 'ready' | 'failed' | 'kept_back';
  failure: string | null;
  provider: string | null;
  left: number;
  withheld: string[] | null;
  items: Suggestion[] | null;
}
/** One saved result in Verity's own words, made without AI. */
export interface Explained {
  id: string;
  kind: 'set_aside' | 'removed' | 'rewritten' | 'unusual' | 'check_failed' | 'checks_passed';
  says: string;
  help: string;
  /** Who can do something about it. */
  need: 'nothing' | 'answer' | 'record';
}
export interface ExplanationView {
  facts: Explained[];
}
/** What a typed answer would do. Without a decision, it says what to write instead. */
export interface Reading { decision: Decision | null; says: string }

@Injectable({ providedIn: 'root' })
export class PlanApi {
  private readonly http = inject(HttpClient);
  private readonly batches = inject(BatchApi);
  private readonly send = <T>(path: string, body: object) => firstValueFrom(this.http.post<T>(`/api/batches/${path}`, body));

  get = (batch: string, reader: DestroyRef) => read(this.http.get<PlanState>(`/api/batches/${batch}/plan`), reader);
  /** Read by fixed rules in Verity's own API. No AI is asked and nothing is saved. */
  read = (batch: string, question: string, text: string) => this.send<Reading>(`${batch}/questions/${question}/read`, { text });
  answer = (batch: string, question: string, decision: Decision, typed: string | null) =>
    this.send<PlanState>(`${batch}/questions/${question}/answer`, { decision, typed }).finally(this.batches.changed);
  suggestions = (batch: string, reader: DestroyRef) => read(this.http.get<Suggestions>(`/api/batches/${batch}/suggestions`), reader);
  /** Answers nothing. It only asks for suggestions. */
  suggest = (batch: string, runId: string) => this.send<Suggestions>(`${batch}/suggestions`, { runId });
  explanations = (batch: string, reader: DestroyRef) => read(this.http.get<ExplanationView>(`/api/batches/${batch}/explanations`), reader);
  submit = (batch: string, runId: string) => this.send<PlanState>(`${batch}/questions/submit`, { runId }).finally(this.batches.changed);
  /** The version and fingerprint on screen, so a plan that changed meanwhile can't be approved by mistake. */
  decide = (batch: string, runId: string, plan: PlanVersion, decision: PlanAnswer, comment: string) =>
    this.send<PlanState>(`${batch}/plan`, { runId, version: plan.version, hash: plan.hash, decision, comment }).finally(this.batches.changed);
  /** The same for a cleaned result. */
  decideOutput = (batch: string, runId: string, output: OutputVersion, decision: PlanAnswer, comment: string) =>
    this.send<PlanState>(`${batch}/output`, { runId, hash: output.hash, decision, comment }).finally(this.batches.changed);
}
