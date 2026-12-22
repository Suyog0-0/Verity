import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { Dataset } from './batch-api';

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
export type Kind = 'unchanged' | 'changed' | 'set_aside' | 'duplicate';
/** One page of a file's rows, in file order, each with what became of it. */
export interface ReviewRows {
  columns: string[];
  page: number;
  pageSize: number;
  total: number;
  counts: { unchanged: number; changed: number; setAside: number; duplicate: number; changedValues: number };
  /** `after` is null for a row that isn't in the clean result. */
  rows: { row: number; kind: Kind; before: string[]; after: string[] | null; reason: string | null; column: string | null; proposed: string | null }[];
}

/** Apart from BatchApi, so the batch list doesn't download it. */
@Injectable({ providedIn: 'root' })
export class ReviewApi {
  private readonly http = inject(HttpClient);

  get = (id: string) => firstValueFrom(this.http.get<Review>(`/api/batches/${id}/review`));
  rows = (id: string, runId: string, dataset: Dataset, show: Kind | null, page: number) =>
    firstValueFrom(this.http.get<ReviewRows>(`/api/batches/${id}/review/${runId}/${dataset}`, { params: { ...(show && { show }), ...(page > 1 && { page }) } }));
  decide = (id: string, run: ReviewRun, decision: 'approved' | 'rejected', comment: string) =>
    firstValueFrom(this.http.post<Review>(`/api/batches/${id}/review`, { revision: run.revision, runId: run.id, decision, comment }));
  retryLoad = (id: string, revision: number) => firstValueFrom(this.http.post<Review>(`/api/batches/${id}/load/retry`, { revision }));
}
