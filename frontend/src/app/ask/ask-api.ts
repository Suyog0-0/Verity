import { HttpClient, HttpErrorResponse, HttpEventType } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { catchError, concatMap, defer, Observable, throwError, timeout } from 'rxjs';

const CUT = { detail: 'The connection was lost before the answer arrived. Check it, then ask again.' };
/** The server can need two minutes to wake up and ends every question after 30 seconds, so a longer silence means that nobody is there. */
const SILENCE_MS = 165_000;

/** How a column's numbers are written is decided once, by the API, so the headline, chart and table can't disagree. */
export interface AskColumn { name: string; type: 'number' | 'date' | 'text'; decimals: number; unit: '%' | '' }

export interface AskAnswer {
  question: string;
  /** False when no query was run: then only headline and followUps are filled. */
  answered: boolean;
  /** The question had several meanings, and followUps are those meanings. */
  unclear: boolean;
  headline: string;
  explanation: string;
  keyNumbers: { label: string; value: number; of: string | null; text: string }[];
  /** The first column labels the marks, the first number after it is drawn. */
  chart: 'bar' | 'line' | null;
  columns: AskColumn[];
  rows: (string | number | null)[][];
  truncated: boolean;
  sql: string | null;
  followUps: string[];
  /** The kind of reason there is no answer. */
  reason?: 'unclear' | 'word' | 'missing' | 'records' | 'calculation' | 'conflict' | 'several' | null;
  /** How the question was read, what was worked out and how, and what the number doesn't say. The explanation has it in one text. */
  detail?: { read: string; calculation: { label: string; text: string }[]; how: string; limits: string[] } | null;
  /** Verity's own rules have no answer, and the question may go to an AI. A person has to press for it. */
  mayAskAi?: boolean;
}

/** What came of asking an AI. It only chose the queries. Every number and every word here is Verity's, and the AI saw no result. */
export interface AgentAnswer {
  question: string;
  outcome: 'answered' | 'unclear' | 'refused' | 'unavailable';
  headline: string;
  /** Every query that ran, as Ask itself shows it. A calculation names it by its id. */
  evidence: { id: string; result: AskAnswer }[];
  calculations: { id: string; says: string; value: string }[];
  choices: string[];
  notes: string[];
  /** All that an AI was given about the question. Empty: none was asked. */
  sent: string[];
  provider?: string | null;
}

/** Something the API really did, sent as it happened. */
export interface AskStep {
  stage: 'read' | 'check' | 'plan' | 'run';
  state: 'active' | 'done' | 'failed';
}
export type AskEvent = { step: AskStep } | { answer: AskAnswer };

@Injectable({ providedIn: 'root' })
export class AskApi {
  private readonly http = inject(HttpClient);

  askAi = (question: string) => this.http.post<AgentAnswer>('/api/ask/agent', { question });

  /** The steps as they happen, then the answer. `after` is how Verity read the question before, for a follow-up such as "and by gender?". Unsubscribing closes the connection, which also stops the work on the server. */
  ask = (question: string, after?: string): Observable<AskEvent> =>
    defer(() => {
      let seen = 0;
      // HttpClient rather than EventSource, which can neither POST nor send the token.
      return this.http.post('/api/ask/stream', { question, after }, { observe: 'events', reportProgress: true, responseType: 'text' }).pipe(
        catchError((e: HttpErrorResponse) => {
          throw new HttpErrorResponse({ status: e.status, url: e.url ?? undefined, error: json(e.error) }); // refused before it began: the reason is still text
        }),
        // One at a time, so that a refusal can't take the steps that came with it.
        concatMap(function* (e): Generator<AskEvent> {
          const ended = e.type === HttpEventType.Response;
          const text = ended ? e.body : e.type === HttpEventType.DownloadProgress ? e.partialText : '';
          const events = (text ?? '').split('\n\n').slice(0, -1); // the last one may still be on its way
          for (; seen < events.length; seen++) yield read(events[seen]);
          if (ended && !events.at(-1)?.startsWith('event: answer')) throw new HttpErrorResponse({ status: 0, url: e.url ?? undefined, error: CUT });
        }),
        timeout({ each: SILENCE_MS, with: () => throwError(() => new HttpErrorResponse({ status: 0, error: CUT })) }),
      );
    });
}

function json(text: unknown): unknown {
  try {
    return JSON.parse(text as string);
  } catch {
    return null;
  }
}

function read(event: string): AskEvent {
  const [, type, data] = /^event: (\w+)\ndata: (.*)$/.exec(event)!;
  const value = JSON.parse(data);
  // A refusal comes as an event, because the response has already begun. From here on it is like any other.
  if (type === 'problem') throw new HttpErrorResponse({ status: value.status, error: value });
  return type === 'answer' ? { answer: value } : { step: value };
}

/** A year is a label, not an amount: 2025, not 2,025. The headline has the same rule: Year in AskService.cs. */
export const isYear = (value: number, { name }: AskColumn) =>
  value >= 1900 && value < 2100 && /(?:^|_)(?<!_(?:per|a|each|every|this|last|previous|prior|in)_)year$/.test(name);

/** A value as the chart and the table both write it. */
export function shown(value: string | number | null, column: AskColumn): string {
  if (value === null) return column.type === 'number' ? '–' : '(none)';
  if (typeof value === 'string') return value;
  return value.toLocaleString('en-US', { useGrouping: !isYear(value, column), minimumFractionDigits: column.decimals, maximumFractionDigits: column.decimals }) + column.unit;
}
export const columnName = (name: string) => name.charAt(0).toUpperCase() + name.slice(1).replaceAll('_', ' ');
/** The chart draws the first number after the labels. */
export const drawnColumn = ({ columns }: AskAnswer) => columns.findIndex((c, i) => i > 0 && c.type === 'number');
