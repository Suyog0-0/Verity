import { HttpClient, HttpErrorResponse, HttpEventType } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { catchError, firstValueFrom, lastValueFrom, of, tap, throwError } from 'rxjs';

export const DATASETS = ['customers', 'policies', 'claims'] as const;
export type Dataset = (typeof DATASETS)[number];
export type BatchStatus = 'collecting' | 'waiting_for_dependencies' | 'ready_to_seal' | 'ready_for_processing' | 'loaded';

export interface Upload {
  id: string;
  dataset: Dataset;
  revision: number;
  fileName: string;
  sizeBytes: number;
  status: 'receiving' | 'valid' | 'invalid' | 'superseded';
  rejectReason: string | null;
  createdAt: string;
}
export interface DatasetState {
  dataset: Dataset;
  expected: boolean;
  state: 'missing' | 'invalid' | 'valid';
  waitingFor: Dataset[];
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
}
export interface BatchSummary {
  id: string;
  status: BatchStatus;
  revision: number;
  expectedDatasets: Dataset[];
  createdAt: string;
}
interface Ticket {
  uploadId: string;
  uploadUrl: string | null;
  contentType: string;
}
export type UploadStep = { name: 'preparing' } | { name: 'uploading'; percent: number } | { name: 'validating' };

export const MAX_BYTES = 50 * 1024 * 1024;

@Injectable({ providedIn: 'root' })
export class BatchApi {
  private readonly http = inject(HttpClient);

  list = () => firstValueFrom(this.http.get<BatchSummary[]>('/api/batches'));
  get = (id: string) => firstValueFrom(this.http.get<Batch>(`/api/batches/${id}`));
  save = (id: string, expectedDatasets: Dataset[]) => firstValueFrom(this.http.put<Batch>(`/api/batches/${id}`, { expectedDatasets }));
  seal = (b: Batch) => firstValueFrom(this.http.post<Batch>(`/api/batches/${b.id}/seal`, { revision: b.revision }));
  revise = (b: Batch) => firstValueFrom(this.http.post<Batch>(`/api/batches/${b.id}/revise`, { revision: b.revision }));

  /** Fingerprint the file, get a one-file URL, send the bytes straight to Storage, then ask the API to check them. */
  async upload(batchId: string, dataset: Dataset, file: File, step: (s: UploadStep) => void): Promise<Batch> {
    step({ name: 'preparing' });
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
    return firstValueFrom(this.http.post<Batch>(`${url}/${ticket.uploadId}/complete`, null));
  }
}

/** The API's own message when there is one, otherwise something the user can act on. */
export function messageFrom(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) return 'Something went wrong. Try again.';
  if (error.status === 401) return 'Your session has ended. Sign in again.';
  if (typeof error.error?.detail === 'string') return error.error.detail;
  if (error.url && !error.url.includes('/api/')) return 'The file didn’t reach storage. Check your connection and choose it again.';
  return 'Verity isn’t responding. Check your connection and try again.';
}
