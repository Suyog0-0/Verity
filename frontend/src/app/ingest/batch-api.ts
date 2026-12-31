import { HttpClient, HttpErrorResponse, HttpEventType } from '@angular/common/http';
import { DestroyRef, inject, Injectable } from '@angular/core';
import { catchError, firstValueFrom, lastValueFrom, Observable, of, tap, throwError } from 'rxjs';
import { userId } from '../core/auth';

export const DATASETS = ['customers', 'policies', 'claims'] as const;
export type Dataset = (typeof DATASETS)[number];
/** What people need to know before they choose a file. The API checks the real thing (Domain/Datasets.cs). */
export const DATASET_INFO: Record<Dataset, { about: string; needs: Dataset | null; columns: string }> = {
  customers: { about: 'Who is insured', needs: null, columns: 'customer_id, age, gender, region, join_date' },
  policies: { about: 'What cover each customer holds', needs: 'customers', columns: 'policy_id, customer_id, type, premium, start_date, end_date' },
  claims: { about: 'What was claimed on each policy', needs: 'policies', columns: 'claim_id, policy_id, claim_date, amount, status' },
};
export type BatchStatus = 'collecting' | 'waiting_for_dependencies' | 'ready_to_seal' | 'on_hold' | 'ready_for_processing' | 'loaded';

export interface Upload {
  id: string;
  dataset: Dataset;
  revision: number;
  fileName: string;
  sizeBytes: number;
  sha256: string;
  status: 'receiving' | 'valid' | 'invalid' | 'superseded';
  rejectReason: string | null;
  createdAt: string;
  /** Every way it can be read. Missing for a CSV with exactly Verity's columns. */
  layout?: Layout | null;
}
/** names: false if no line holds the names of the columns. uneven: records that don't fit the table, in a file that was read with care. */
export interface Format { kind: 'delimited' | 'aligned' | 'json' | 'labels'; separator?: string; starts?: 'blank' | 'label' | number[]; records: number; columns: number; names?: boolean; uneven?: number }
export interface Layout { formats: Format[] }
export interface DatasetSummary {
  dataset: Dataset;
  expected: boolean;
  /** Only the batch list says "uploading": it's a file that was on its way when the list was read. */
  state: 'missing' | 'uploading' | 'invalid' | 'valid';
  waitingFor: Dataset[];
  /** The file that state is about. */
  file?: Pick<Upload, 'fileName' | 'sizeBytes' | 'rejectReason'> | null;
}
export interface DatasetState extends DatasetSummary {
  current: Upload | null;
}
export interface Batch {
  id: string;
  status: BatchStatus;
  revision: number;
  createdAt: string;
  sealedAt: string | null;
  datasets: DatasetState[];
  uploads: Upload[];
  /** As in the list. */
  stage?: string | null;
  /** Why an administrator stopped every change to this batch. */
  heldReason?: string | null;
}
export interface BatchSummary {
  id: string;
  status: BatchStatus;
  revision: number;
  createdAt: string;
  sealedAt: string | null;
  datasets: DatasetSummary[];
  /** Where a finished batch is: preparation, then the decision, then the load. */
  stage?: string | null;
}
/** How a finished batch is being prepared. "queued" until a worker picks it up. */
export interface Preparation {
  status: string;
  attempt: number;
  outcomeMessage: string | null;
  finishedAt: string | null;
  steps: { status: string; finishedAt: string | null; facts: Record<string, number> & { model?: string } | null }[];
  report: Report | null;
  /** The plan the run is using now. A repair replaces the first one. */
  rules: Rule[] | null;
  planVersion: number | null;
  /** A person approved that plan, and nothing withdrew it. */
  approved?: boolean;
  /** The same for the cleaned result of that plan. */
  outputApproved?: boolean;
}
export interface Report {
  totals: Ledger;
  datasets: Partial<Record<Dataset, Ledger & { reasons: Record<string, number> }>>;
  changes: (Rule & { changed: number })[];
  suspicious: { dataset: Dataset; column: string; what: string; count: number }[];
  checks: { passed: number };
  /** Why no AI model was asked, in a sentence. Missing if the plan holds a model's ideas. */
  modelSkipped?: string;
  provenance: { inputs: Record<string, string>; outputs: Record<string, string>; planVersion: number; planSha256: string; checksVersion: number; checksSha256: string };
}
/** A rule as it was frozen. One that rewrites values has either `becomes`, for spellings, or `formats`, for dates. */
export interface Rule {
  id: string;
  dataset: Dataset;
  column?: string;
  values?: string[];
  becomes?: string;
  formats?: string[];
  op?: string;
  style?: string;
  factor?: number;
  detects: string;
  does: string;
  reason: string;
  severity: 'low' | 'medium' | 'high';
  confidence: number;
  /** 'approved': a person approved these spellings in advance, for this exact file only. 'person': their answer to a question about this batch. */
  origin?: 'system' | 'model' | 'approved' | 'person';
  /** What the cleaned value no longer says. The original always stays. */
  loses?: string;
  /** How many values or rows it was expected to touch when the files were measured. */
  expected?: number;
}
interface Ledger {
  received: number;
  clean: number;
  set_aside: number;
  duplicates: number;
}
/** One word for a dataset's place in its batch. "waiting" is a valid file whose parent file isn't here yet. */
export type FileState = 'valid' | 'waiting' | 'invalid' | 'uploading' | 'missing' | 'not_included';
export const fileState = (d: DatasetSummary): FileState =>
  !d.expected ? 'not_included' : d.state === 'valid' && d.waitingFor.length ? 'waiting' : d.state;

export const isFinished = (status: BatchStatus) => status === 'ready_for_processing' || status === 'loaded';

/** The status to show: a rejected file matters more than what else is missing. */
export const shownStatus = (b: { status: BatchStatus; datasets: DatasetSummary[]; stage?: string | null }) =>
  !isFinished(b.status) && b.status !== 'on_hold' && b.datasets.some((d) => fileState(d) === 'invalid') ? 'rejected'
    : b.stage === 'rejected' ? 'result_rejected' // "rejected" alone is about a file
    : b.stage && SHOWN_STAGES.includes(b.stage) ? b.stage : b.status;
const SHOWN_STAGES = ['awaiting_answers', 'awaiting_approval', 'plan_rejected', 'awaiting_output_review', 'output_rejected', 'ready_for_review', 'approved', 'loading', 'load_failed', 'failed', 'blocked'];

// Not Angular's number pipe: that would add 6 kB to the app's first load.
export const num = (value: number) => value.toLocaleString('en');

/** "customers, policies and claims" */
export const listOf = (names: readonly string[]) => names.join(', ').replace(/, ([^,]*)$/, ' and $1');

/** What the user has to do before the batch can be finished, or '' when nothing is in the way. */
export function whatIsNeeded(batch: { datasets: DatasetSummary[] }): string {
  const expected = batch.datasets.filter((d) => d.expected);
  const rejected = expected.filter((d) => d.state === 'invalid').map((d) => d.dataset);
  if (rejected.length) return `Replace the rejected ${listOf(rejected)} file${rejected.length > 1 ? 's' : ''}`;
  const missing = expected.filter((d) => d.state === 'missing').map((d) => d.dataset);
  if (missing.length) return `Upload ${listOf(missing)}`;
  if (expected.some((d) => d.state === 'uploading')) return 'Wait for the upload to end';
  const parents = expected.flatMap((d) => d.waitingFor);
  return parents.length ? `Add ${listOf(parents)} to this batch` : '';
}

/** Reads something for a page or a part of it. Once that is gone the request is stopped, and nothing that waited for it goes on. */
export const read = <T>(answer: Observable<T>, reader: DestroyRef) => new Promise<T>((done, fail) => {
  const reading = answer.subscribe({ next: done, error: fail });
  reading.add(reader.onDestroy(() => reading.unsubscribe()));
});
/** Shown beside what was there before, while the checks go on. */
export const OUTDATED = 'The last check failed, so this may be out of date. Verity checks again every few seconds.';

interface Ticket {
  uploadId: string;
  uploadUrl: string | null;
  contentType: string;
}
export type UploadStep = { name: 'preparing' } | { name: 'uploading'; percent: number } | { name: 'validating' };

export const MAX_BYTES = 50 * 1024 * 1024;
export const fileSize = (bytes: number) =>
  bytes < 1024 ? `${bytes} bytes` : bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;

@Injectable({ providedIn: 'root' })
export class BatchApi {
  private readonly http = inject(HttpClient);

  private last?: { user: string; batches: BatchSummary[] };
  /** The list as it was read last, to show at once while a new one is on its way. Only this person's, and never from before a change made here. */
  get kept() { return this.last?.user === userId() ? this.last?.batches : undefined; }
  changed = () => (this.last = undefined);

  list = async (reader: DestroyRef) => {
    const user = userId();
    const batches = await read(this.http.get<BatchSummary[]>('/api/batches'), reader);
    this.last = user ? { user, batches } : undefined;
    return batches;
  };
  get = (id: string, reader: DestroyRef) => read(this.http.get<Batch>(`/api/batches/${id}`), reader);
  preparation = (id: string, reader: DestroyRef) => read(this.http.get<Preparation>(`/api/batches/${id}/preparation`), reader);
  save = (id: string, expectedDatasets: Dataset[]) => this.change(this.http.put<Batch>(`/api/batches/${id}`, { expectedDatasets }));
  seal = (b: Batch) => this.change(this.http.post<Batch>(`/api/batches/${b.id}/seal`, { revision: b.revision }));
  revise = (b: Batch) => this.change(this.http.post<Batch>(`/api/batches/${b.id}/revise`, { revision: b.revision }));
  private change = (answer: Observable<Batch>) => firstValueFrom(answer).finally(this.changed);

  /** Fingerprint the file, get a one-file URL, send the bytes straight to Storage, then ask the API to check them. */
  async upload(batchId: string, dataset: Dataset, file: File, step: (s: UploadStep) => void): Promise<Batch> {
    step({ name: 'preparing' });
    this.changed();
    const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', await file.arrayBuffer()));
    const sha256 = Array.from(hash, (byte) => byte.toString(16).padStart(2, '0')).join('');
    const url = `/api/batches/${batchId}/uploads`;
    const ticket = await firstValueFrom(this.http.post<Ticket>(url, { dataset, fileName: file.name, sizeBytes: file.size, sha256 }));

    if (ticket.uploadUrl) {
      step({ name: 'uploading', percent: 0 });
      await lastValueFrom(
        this.http
          .put(ticket.uploadUrl, file, { headers: { 'Content-Type': ticket.contentType, 'If-None-Match': '*' }, responseType: 'text', observe: 'events', reportProgress: true })
          .pipe(
            tap((event) => {
              if (event.type === HttpEventType.UploadProgress)
                step({ name: 'uploading', percent: Math.round((100 * event.loaded) / (event.total ?? file.size)) });
            }),
            // 412: an earlier try did arrive and only its reply was lost. The API checks the stored file next either way.
            catchError((e: HttpErrorResponse) => (e.status === 412 ? of(null) : throwError(() => e))),
          ),
      );
    }
    step({ name: 'validating' });
    return this.change(this.http.post<Batch>(`${url}/${ticket.uploadId}/complete`, null));
  }
}

/** The API's own message when there is one, otherwise something the user can act on. */
export function messageFrom(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) return 'Something went wrong. Try again.';
  if (error.status === 401) return 'Your session has ended. Sign in again.';
  if (typeof error.error?.detail === 'string') return error.error.detail;
  if (error.status === 404 && error.url?.includes('/api/')) return 'That address doesn’t lead to anything. Go back to your batches.'; // an id that isn't one: refused before the API's own message
  if (error.url && !error.url.includes('/api/')) return 'The file didn’t reach storage. Check your connection and choose it again.';
  return navigator.onLine ? 'Verity isn’t responding. Check your connection and try again.' : 'You’re offline. Connect to the internet and try again.';
}
