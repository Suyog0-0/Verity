import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom } from 'rxjs';

export interface AskAnswer {
  question: string;
  /** False when the data can't answer: then only headline, followUps and model are filled. */
  answered: boolean;
  headline: string;
  explanation: string;
  keyNumbers: { label: string; value: number; of: string | null }[];
  /** The first column labels the marks, the first number after it is drawn. */
  chart: 'bar' | 'line' | null;
  columns: { name: string; type: 'number' | 'date' | 'text' }[];
  rows: (string | number | null)[][];
  truncated: boolean;
  sql: string | null;
  followUps: string[];
  model: string;
}

@Injectable({ providedIn: 'root' })
export class AskApi {
  private readonly http = inject(HttpClient);

  ask = (question: string) => firstValueFrom(this.http.post<AskAnswer>('/api/ask', { question }));
}

export const shownNumber = (value: number) => value.toLocaleString('en-US', { minimumFractionDigits: Number.isInteger(value) ? 0 : 2, maximumFractionDigits: 2 });
export const columnName = (name: string) => name.charAt(0).toUpperCase() + name.slice(1).replaceAll('_', ' ');
