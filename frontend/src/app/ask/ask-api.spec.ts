import { HttpErrorResponse, HttpEventType, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AskApi, shown } from './ask-api';

const event = (type: string, data: unknown) => `event: ${type}\ndata: ${JSON.stringify(data)}\n\n`;
const step = (stage: string, state: string) => event('step', { stage, state, model: null, provider: null, note: null });

describe('AskApi', () => {
  function open() {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const seen: string[] = [];
    let error: HttpErrorResponse | undefined;
    const asking = TestBed.inject(AskApi).ask('How many?').subscribe({ next: (e) => seen.push('step' in e ? `${e.step.stage} ${e.step.state}` : `answer ${e.answer.headline}`), error: (e) => (error = e) });
    const request = TestBed.inject(HttpTestingController).expectOne('/api/ask/stream');
    const arrive = (partialText: string) => request.event({ type: HttpEventType.DownloadProgress, loaded: partialText.length, partialText });
    return { seen, request, arrive, asking, error: () => error };
  }

  it('passes on each step once, however the text is cut on the way', () => {
    const { seen, request, arrive } = open();
    const all = step('model', 'active') + step('model', 'done') + event('answer', { headline: 'Claims: 20\n\nevent: step' });
    for (let end = 0; end <= all.length; end += 7) arrive(all.slice(0, end));
    expect(seen).toEqual(['model active', 'model done']);
    request.flush(all);
    expect(seen).toEqual(['model active', 'model done', 'answer Claims: 20\n\nevent: step']);
  });

  it('works when a proxy holds everything back until the end', () => {
    const { seen, request } = open();
    request.flush(step('model', 'active') + event('answer', { headline: 'Claims: 20' }));
    expect(seen).toEqual(['model active', 'answer Claims: 20']);
  });

  it('keeps the steps that came with a refusal, and its message', () => {
    const { seen, arrive, error } = open();
    arrive(step('model', 'active') + step('model', 'failed') + event('problem', { status: 503, code: 'models_unavailable', detail: 'No AI model is available right now.' }));
    expect(seen).toEqual(['model active', 'model failed']);
    expect([error()!.status, error()!.error.detail]).toEqual([503, 'No AI model is available right now.']);
  });

  it('reads a refusal from before the stream began', () => {
    const { request, error } = open();
    request.flush(JSON.stringify({ detail: 'You can ask 20 questions a minute.' }), { status: 429, statusText: 'Too Many Requests' });
    expect([error()!.status, error()!.error.detail]).toEqual([429, 'You can ask 20 questions a minute.']);
  });

  it('counts a stream without an answer as a lost connection', () => {
    const { request, error } = open();
    request.flush(step('model', 'active'));
    expect(error()!.status).toBe(0);
    expect(error()!.error.detail).toContain('The connection was lost');
  });

  it('gives up once the server must have ended the question long ago', async () => {
    vi.useFakeTimers();
    const { request, arrive, error } = open();
    await vi.advanceTimersByTimeAsync(100_000); // waking the server
    arrive(step('model', 'active'));
    await vi.advanceTimersByTimeAsync(160_000);
    expect(error()).toBeUndefined();
    await vi.advanceTimersByTimeAsync(6_000);
    expect(error()!.error.detail).toContain('The connection was lost');
    expect(request.cancelled).toBe(true);
    vi.useRealTimers();
  });

  it('closes the connection when nobody waits any more', () => {
    const { request, asking } = open();
    asking.unsubscribe();
    expect(request.cancelled).toBe(true);
  });

  it('writes a value the way its column says, never as zero or as a missing one', () => {
    const column = (name: string, decimals = 0, unit: '%' | '' = '') => ({ name, type: 'number' as const, decimals, unit });
    expect([shown(43328132456.32, column('total', 2)), shown(0.0004, column('rate', 5)), shown(-84210.5, column('gap', 2)), shown(12.5, column('share_percent', 2, '%')), shown(0, column('n')), shown(null, column('n')), shown(2025, column('claim_year')), shown(null, { name: 'reason', type: 'text', decimals: 0, unit: '' })])
      .toEqual(['43,328,132,456.32', '0.00040', '-84,210.50', '12.50%', '0', '–', '2025', '(none)']);
  });

  it('writes a year without a comma and an amount with one, as the headline does', () => {
    const write = (name: string, value: number, decimals = 0) => shown(value, { name, type: 'number', decimals, unit: '' });
    expect([write('claim_year', 2023), write('year', 2025), write('average_join_year', 2023.5, 2)]).toEqual(['2023', '2025', '2023.50']);
    expect([write('claims', 2023), write('claims_per_year', 2023), write('claims_last_year', 2023), write('claims', 600000), write('amount_by_year', 600000)])
      .toEqual(['2,023', '2,023', '2,023', '600,000', '600,000']);
  });
});
