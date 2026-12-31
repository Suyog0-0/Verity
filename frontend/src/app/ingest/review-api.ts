import { HttpClient } from '@angular/common/http';
import { DestroyRef, inject, Injectable } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { BatchApi, Dataset, read } from './batch-api';

export interface ReviewRun {
  id: string;
  revision: number;
  current: boolean;
  finishedAt: string | null;
  decision: 'approved' | 'rejected' | null;
  comment: string | null;
  decidedAt: string | null;
  /** Newest first. */
  loads: {
    status: 'queued' | 'loading' | 'loaded' | 'failed' | 'superseded';
    attempt: number;
    counts: Partial<Record<Dataset, { added: number; alreadyThere: number }>> | null;
    message: string | null;
    createdAt: string;
    finishedAt: string | null;
  }[];
}
/** Every prepared revision of a batch, newest first. */
export interface Review {
  canDecide: boolean;
  runs: ReviewRun[];
}
/** Why a row was set aside. */
export const REASONS: Record<string, string> = {
  missing: 'a required value is missing', bad_format: 'a value can’t be read safely', out_of_range: 'a value is impossible',
  unknown_category: 'a value has no known meaning', duplicate_id: 'one reference has different details', wrong_order: 'dates are in the wrong order',
  orphan: 'the row it belongs to doesn’t exist', parent_set_aside: 'the row it belongs to was set aside', before_parent: 'the claim is older than its policy',
  unread: 'its values can’t be put into columns without guessing',
};
export type Kind = 'unchanged' | 'changed' | 'set_aside' | 'duplicate';
/** One page of a file's rows, in file order, each with what became of it. */
export interface ReviewRows {
  columns: string[];
  page: number;
  pageSize: number;
  total: number;
  counts: { unchanged: number; changed: number; setAside: number; duplicate: number; changedValues: number };
  /** `after` is null for a row that isn't in the clean result. */
  rows: { row: number; kind: Kind; before: string[]; after: string[] | null; reason: string | null; column: string | null; proposed: string | null;
    /** Where the record starts in the uploaded file, and each value's own line (0: not from the file). Missing when a row is simply a line. */
    line?: number | null; lines?: number[] | null }[];
}

/** Apart from BatchApi, so the batch list doesn't download it. */
@Injectable({ providedIn: 'root' })
export class ReviewApi {
  private readonly http = inject(HttpClient);
  private readonly batches = inject(BatchApi);

  get = (id: string, reader: DestroyRef) => read(this.http.get<Review>(`/api/batches/${id}/review`), reader);
  rows = (id: string, runId: string, dataset: Dataset, show: Kind | null, page: number, masked: boolean, reader: DestroyRef) =>
    read(this.http.get<ReviewRows>(`/api/batches/${id}/review/${runId}/${dataset}`, { params: { ...(show && { show }), ...(page > 1 && { page }), ...(masked && { masked }) } }), reader);
  decide = (id: string, run: ReviewRun, decision: 'approved' | 'rejected', comment: string) =>
    firstValueFrom(this.http.post<Review>(`/api/batches/${id}/review`, { revision: run.revision, runId: run.id, decision, comment })).finally(this.batches.changed);
  retryLoad = (id: string, revision: number) => firstValueFrom(this.http.post<Review>(`/api/batches/${id}/load/retry`, { revision })).finally(this.batches.changed);
}
