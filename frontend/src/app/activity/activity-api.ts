import { HttpClient } from '@angular/common/http';
import { DestroyRef, inject, Injectable } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { num, read } from '../ingest/batch-api';

export type WorkerName = 'prepare' | 'load' | 'email';
/** One thing that happened, as the work itself recorded it. */
export interface Entry {
  key: string;
  at: string;
  startedAt: string | null;
  batchId: string;
  emailId: string | null;
  worker: WorkerName | null;
  type: string;
  status: string;
  attempt: number | null;
  message: string | null;
  detail: { revision?: number; stage?: string; dataset?: string; subject?: string; rows?: number; count?: number; column?: string; version?: number; reason?: string; origin?: string } | null;
}
export interface EntryPage { entries: Entry[]; next: string | null }
export interface WorkerState { name: WorkerName; state: 'running' | 'idle' | 'offline' | 'unknown' | 'unavailable'; startedAt: string | null; seenAt: string | null }
export interface Task {
  batchId: string;
  revision: number;
  worker: WorkerName | null;
  stage: string;
  state: string;
  since: string | null;
  attempt: number;
  retryAt: string | null;
  lastActivity: string | null;
  message: string | null;
}
export interface Stage { key: string; worker: WorkerName | null; state: string; startedAt: string | null; finishedAt: string | null; seconds: number | null }
export type Counts = Partial<Record<EmailStatus, number>>;
export interface Overview { workers: WorkerState[]; tasks: Task[]; emails: Counts }
export interface BatchActivity { now: Task; stages: Stage[]; emails: Counts; history: EntryPage }

export const EMAIL_STATUSES = ['queued', 'sending', 'retry', 'sent', 'failed'] as const;
export type EmailStatus = (typeof EMAIL_STATUSES)[number];
export interface Email {
  id: string;
  subject: string;
  recipient: string;
  batchId: string;
  type: string;
  status: EmailStatus;
  attempts: number;
  createdAt: string;
  lastAttemptAt: string | null;
  nextAttemptAt: string | null;
  sentAt: string | null;
  problem: string | null;
}
export interface EmailPage { emails: Email[]; total: number; page: number; pageSize: number; counts: Counts }
export interface EmailDetail { email: Email; response: string | null; problemKind: string | null; canRetry: boolean; retryNote: string; history: Entry[] }

/** Only what was filled in goes in the address. */
export const filled = (values: Record<string, string | number | undefined>) =>
  Object.fromEntries(Object.entries(values).filter(([, v]) => v !== undefined && v !== '')) as Record<string, string | number>;

@Injectable({ providedIn: 'root' })
export class ActivityApi {
  private readonly http = inject(HttpClient);
  overview = (reader: DestroyRef) => read(this.http.get<Overview>('/api/activity/overview'), reader);
  list = (query: Record<string, string | undefined>, reader: DestroyRef) => read(this.http.get<EntryPage>('/api/activity', { params: filled(query) }), reader);
  batch = (id: string, reader: DestroyRef) => read(this.http.get<BatchActivity>(`/api/batches/${id}/activity`), reader);
  emails = (query: Record<string, string | number | undefined>, reader: DestroyRef) => read(this.http.get<EmailPage>('/api/emails', { params: filled(query) }), reader);
  email = (id: string, reader: DestroyRef) => read(this.http.get<EmailDetail>(`/api/emails/${id}`), reader);
  sendAgain = (id: string) => firstValueFrom(this.http.post<void>(`/api/notifications/${id}/requeue`, null));
}

export const SOON = 5_000, LATER = 30_000;
/**
 * Reads now, then again after `wait()`, for as long as the page is there and somebody is looking at it: never two at once,
 * and at once when they come back to it. What it reads is the database's own record, so a missed round loses nothing.
 */
export function keepReading(what: () => Promise<unknown>, wait: () => number, gone: DestroyRef): () => Promise<void> {
  let timer: ReturnType<typeof setTimeout> | undefined, left = false, busy = false;
  const round = async () => {
    clearTimeout(timer);
    if (busy || left) return;
    if (!document.hidden) {
      busy = true;
      await what().finally(() => (busy = false));
    }
    if (!left) timer = setTimeout(() => void round(), wait());
  };
  const back = () => { if (!document.hidden) void round(); };
  document.addEventListener('visibilitychange', back);
  gone.onDestroy(() => { left = true; clearTimeout(timer); document.removeEventListener('visibilitychange', back); });
  void round();
  return round;
}

/** The newest page over what is already shown. An entry that went on keeps its key and is replaced, so nothing shows twice. */
export function merged(shown: EntryPage | null, newest: EntryPage): EntryPage {
  const keys = new Set(newest.entries.map((e) => e.key));
  // So much happened since that the two don't meet: start again instead of hiding a gap.
  if (!shown || (newest.next && !shown.entries.some((e) => keys.has(e.key)))) return newest;
  const older = shown.entries.filter((e) => !keys.has(e.key));
  return older.length ? { entries: [...newest.entries, ...older].sort((a, b) => (a.at < b.at ? 1 : a.at > b.at ? -1 : a.key < b.key ? 1 : -1)), next: shown.next } : newest;
}

// ---------- Words ----------

export const WORKERS: Record<WorkerName, string> = { prepare: 'Prepare worker', load: 'Load worker', email: 'Email worker' };
export const STAGES: Record<string, string> = {
  files: 'Upload the files and finish the batch',
  verify: 'Check the files haven’t changed', profile: 'Measure the data and find problems', questions: 'Answer what only you can know', plan: 'Write the cleaning plan', approve: 'Approve the cleaning plan', clean: 'Clean a copy in an isolated sandbox', approve_output: 'Approve the cleaned result',
  check: 'Check every row of the result', repair: 'Repair the plan and try again', save: 'Save the result for review',
  review: 'Review the result and decide', load: 'Load the approved rows',
};
/** The run's own statuses, as the stage each belongs to. */
const RUN_STAGES: Record<string, string> = {
  verifying_inputs: 'verify', profiling: 'profile', generating_rules: 'plan', plan_frozen: 'plan', checking_approval: 'clean', executing: 'clean', checking_output: 'check', validating_outputs: 'check', repairing: 'repair', storing: 'save', prepare: 'verify',
};
export const stageOf = (stage: string) => STAGES[RUN_STAGES[stage] ?? stage] ?? stage.replaceAll('_', ' ');
export const EMAIL_TYPES: Record<string, string> = { upload_accepted: 'File received', preparation_finished: 'Preparation result', load_finished: 'Loading result' };

/** What was done, for a type and how it ended. A type from a newer API is shown by its own name. */
export function said(e: Entry): string {
  const file = `${(e.detail?.dataset ?? 'a').replace(/^./, (c) => c.toUpperCase())} file`;
  const rows = e.detail?.rows;
  const words: Record<string, string | Record<string, string>> = {
    batch_created: 'Batch created', batch_finished: 'Batch finished and its files locked', batch_reopened: `Batch reopened as revision ${e.detail?.revision ?? ''}`,
    batch_held: 'Batch put on hold', batch_released: 'Hold removed',
    upload_accepted: `${file} checked and accepted`, upload_rejected: `${file} rejected`,
    prepare_started: (e.attempt ?? 1) > 1 ? `Preparation started again, attempt ${e.attempt}` : 'Preparation started',
    prepare_stage: e.detail?.stage === 'generating_rules' ? 'Match the values to rules' : e.detail?.stage === 'plan_frozen' ? 'Freeze the plan' : e.detail?.stage === 'checking_approval' ? 'Check your approval of the plan' : e.detail?.stage === 'checking_output' ? 'Check that the approved result hasn’t changed' : stageOf(e.detail?.stage ?? ''),
    prepare_finished: { completed: 'Result ready for review', failed: 'Preparation failed', blocked: 'Preparation stopped', cancelled: 'Preparation dropped, because the batch was reopened' },
    questions_asked: `${e.detail?.count ?? ''} ${e.detail?.count === 1 ? 'question' : 'questions'} for you`.trim(),
    question_answered: `Question about ${e.detail?.dataset}, ${e.detail?.column} answered`, answer_changed: `Answer about ${e.detail?.dataset}, ${e.detail?.column} changed`,
    plan_proposed: 'Cleaning plan ready for approval', plan_revised: `Cleaning plan version ${e.detail?.version}${e.detail?.origin === 'repair' ? ', after a failed check,' : ''} ready for approval`,
    plan_approved: `Cleaning plan version ${e.detail?.version} approved`, plan_rejected: `Cleaning plan version ${e.detail?.version} rejected`, plan_revision_requested: 'Another version of the cleaning plan requested',
    output_ready: `Files cleaned by plan version ${e.detail?.version}, result ready for approval`, output_approved: `Cleaned result of plan version ${e.detail?.version} approved`,
    output_rejected: `Cleaned result of plan version ${e.detail?.version} rejected`, output_revision_requested: `Changes to the cleaned result of plan version ${e.detail?.version} requested`,
    approval_withdrawn: `Approval of ${e.detail?.stage === 'output' ? 'the cleaned result of ' : ''}plan version ${e.detail?.version} withdrawn, because ${e.detail?.reason === 'answer_changed' ? 'an answer changed' : e.detail?.reason === 'output_returned' ? 'you asked for changes to its result' : 'the plan changed'}`,
    review_approved: 'Result approved', review_rejected: 'Result rejected',
    load_requested: 'Load requested', load_started: 'Loading started',
    load_finished: { completed: rows === undefined ? 'Rows loaded' : `${num(rows)} new ${rows === 1 ? 'row' : 'rows'} loaded`, failed: 'Loading failed', cancelled: 'Load dropped, because the batch was reopened' },
    email_queued: 'Email queued', email_sent: 'Email accepted by the mail server', email_gave_up: 'Verity stopped trying to send this email', email_requeued: 'Email put back in the queue',
    email_attempt: { running: `Sending, attempt ${e.attempt}`, completed: `Accepted by the mail server, attempt ${e.attempt}`, failed: `Attempt ${e.attempt} to send failed`, interrupted: `Attempt ${e.attempt} was cut off` },
  };
  const word = words[e.type];
  return (typeof word === 'string' ? word : word?.[e.status]) ?? e.type.replaceAll('_', ' ');
}
const BY_A_PERSON = ['question_answered', 'answer_changed', 'plan_approved', 'plan_rejected', 'plan_revision_requested', 'output_approved', 'output_rejected', 'output_revision_requested', 'batch_created', 'batch_finished', 'batch_reopened', 'review_approved', 'review_rejected', 'load_requested', 'email_requeued'];
export const whoDid = (e: Entry) => e.worker && e.type !== 'email_queued' ? WORKERS[e.worker] : e.type === 'batch_held' || e.type === 'batch_released' ? 'An administrator' : BY_A_PERSON.includes(e.type) ? 'You' : 'Verity';

/** "3 min 4 s" */
export function lasted(seconds: number): string {
  const s = Math.max(0, Math.round(seconds));
  if (s < 1) return 'under 1 s';
  const [d, h, m] = [Math.floor(s / 86400), Math.floor(s / 3600) % 24, Math.floor(s / 60) % 60];
  return d ? `${d} d${h ? ` ${h} h` : ''}` : h ? `${h} h${m ? ` ${m} min` : ''}` : m ? `${m} min${s % 60 ? ` ${s % 60} s` : ''}` : `${s} s`;
}
export const between = (from: string, to: string | number = Date.now()) => lasted((new Date(to).getTime() - new Date(from).getTime()) / 1000);
/** Whole minutes, so that it doesn't look like a clock that stands still. */
export function ago(at: string): string {
  const s = (Date.now() - new Date(at).getTime()) / 1000;
  return s < 60 ? 'just now' : `${lasted(s < 3600 ? s - (s % 60) : s)} ago`;
}
