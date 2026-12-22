import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ReviewRun } from './review-api';
import { ReviewPanel } from './review-panel';
import { REPORT } from './review-panel.fixture';

const URL = '/api/batches/b1/review';
type Load = ReviewRun['loads'][number];
const load = (change: Partial<Load>): Load => ({ status: 'queued', attempt: 0, counts: null, message: null, createdAt: '2026-12-22T10:00:00Z', finishedAt: null, ...change });
const review = (change: Partial<ReviewRun> = {}, canDecide = true) => ({ canDecide, runs: [
  { id: 'r1', revision: 3, current: true, finishedAt: '2026-12-22T09:00:00Z', decision: null, comment: null, decidedAt: null, loads: [], ...change } as ReviewRun] });
const approved = (...loads: Load[]) => review({ decision: 'approved', decidedAt: '2026-12-22T10:00:00Z', loads });

describe('ReviewPanel', () => {
  let fixture: ComponentFixture<ReviewPanel>;
  let http: HttpTestingController;
  let loaded = 0;
  const page = () => fixture.nativeElement as HTMLElement;
  const text = () => page().textContent!.replace(/\s+/g, ' ');
  const chip = () => page().querySelector('app-status-chip')!.textContent!.trim();
  const button = (name: string) => [...page().querySelectorAll('button')].find((b) => b.textContent!.trim() === name);
  const settle = async () => {
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
  };
  const click = async (name: string) => {
    button(name)!.click();
    await settle();
  };
  const type = async (id: string, value: string) => {
    const box = page().querySelector<HTMLTextAreaElement>(`#${id}`)!;
    box.value = value;
    box.dispatchEvent(new Event('input'));
    await settle();
  };
  const answer = async (body: object, url = URL, method = 'GET') => {
    const request = http.expectOne({ url, method });
    request.flush(body);
    await settle();
    return request.request.body;
  };

  beforeEach(() => {
    vi.useFakeTimers();
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) { this.open = true; };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) { this.open = false; };
    TestBed.configureTestingModule({ imports: [ReviewPanel], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ReviewPanel);
    fixture.componentRef.setInput('batch', 'b1');
    fixture.componentRef.setInput('report', REPORT);
    loaded = 0;
    fixture.componentInstance.loaded.subscribe(() => loaded++);
    fixture.detectChanges();
  });
  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
    http.verify();
  });

  it('adds up the rows, gives reasons, and waits for a decision', async () => {
    expect(text()).toContain('Loading review…');
    await answer(review());
    expect(chip()).toBe('Awaiting review');
    expect(text()).toContain('5,030 rows received = 4,935 clean + 65 set aside + 30 exact copies removed');
    expect(text()).toContain('270 values were rewritten in a standard form. All 60 quality checks passed');
    expect(text().indexOf('40: a required value is missing')).toBeLessThan(text().indexOf('25: a value is impossible'));
    expect(text()).toContain('N., Nth → North');
    for (const print of ['aaa111', 'bbb222', 'ccc333', 'ddd444']) expect(text()).toContain(print);
    await vi.advanceTimersByTimeAsync(60_000); // nothing changes by itself, so afterEach fails if it asked again
  });

  it('approves only after confirming, sends exactly the result on screen, and follows the load to the end', async () => {
    await answer(review());
    await click('Approve');
    expect(text()).toContain('4,935 customers will be loaded. The 65 rows set aside won’t.');
    http.expectNone({ method: 'POST' });
    await type('approve-note', 'Looks right');
    await click('Approve and load');
    expect(await answer(approved(load({})), URL, 'POST')).toEqual({ revision: 3, runId: 'r1', decision: 'approved', comment: 'Looks right' });
    await answer(approved(load({})));
    expect(chip()).toBe('Approved');
    expect(text()).toContain('Nothing is loaded yet.');
    expect(button('Approve') ?? button('Reject')).toBeUndefined();
    expect(document.activeElement?.id ?? '').toBe(page().isConnected ? 'review' : '');

    await vi.advanceTimersByTimeAsync(4000);
    await answer(approved(load({ status: 'loading', attempt: 1 })));
    expect(chip()).toBe('Loading');
    expect(loaded).toBe(0);
    await vi.advanceTimersByTimeAsync(4000);
    await answer(approved(load({ status: 'loaded', attempt: 1, finishedAt: '2026-12-22T10:05:00Z', counts: { customers: { added: 4900, alreadyThere: 35 } } })));
    expect(chip()).toBe('Loaded');
    expect(text()).toContain('Added 4,900 customers (35 more were already there).');
    expect(loaded).toBe(1);
    await vi.advanceTimersByTimeAsync(60_000);
  });

  it('needs a reason to reject, then says the result can never be loaded', async () => {
    await answer(review());
    await click('Reject');
    expect(button('Reject result')!.disabled).toBe(true);
    await type('reject-note', '   ');
    expect(button('Reject result')!.disabled).toBe(true);
    await type('reject-note', 'Wrong month');
    await click('Reject result');
    const after = review({ decision: 'rejected', comment: 'Wrong month', decidedAt: '2026-12-22T10:00:00Z' });
    expect(await answer(after, URL, 'POST')).toMatchObject({ decision: 'rejected', comment: 'Wrong month' });
    await answer(after);
    expect(chip()).toBe('Rejected');
    expect(text()).toContain('“Wrong month”');
    expect(text()).toContain('It can’t be loaded.');
  });

  it('explains a failed load and tries it again without a new decision', async () => {
    await answer(approved(load({ status: 'failed', message: 'It clashed. Nothing was loaded.' })));
    expect(chip()).toBe('Loading failed');
    expect(text()).toContain('It clashed. Nothing was loaded.');
    await click('Try the load again');
    const again = approved(load({ createdAt: '2026-12-22T11:00:00Z' }), load({ status: 'failed' }));
    expect(await answer(again, '/api/batches/b1/load/retry', 'POST')).toEqual({ revision: 3 });
    await answer(again);
    expect(chip()).toBe('Approved');
  });

  it('offers no decision to someone who isn’t on the list', async () => {
    await answer(review({}, false));
    expect(text()).toContain('isn’t on the list of people who can approve');
    expect(button('Approve') ?? button('Reject')).toBeUndefined();
  });

  it('shows a refusal and keeps the buttons', async () => {
    await answer(review());
    await click('Approve');
    await click('Approve and load');
    http.expectOne({ url: URL, method: 'POST' }).flush({ detail: 'The batch has changed since you opened it.' }, { status: 409, statusText: 'x' });
    await settle();
    expect(page().querySelector('[role=alert] .notice')!.textContent).toContain('The batch has changed');
    expect(chip()).toBe('Awaiting review');
    expect(button('Approve')).toBeDefined();
  });

  it('puts each original value beside the new one, with the reason', async () => {
    await answer(review());
    await click('customers');
    expect(text()).toContain('Loading rows…');
    await answer({ columns: ['customer_id', 'region', 'join_date'], limit: 50,
      changed: [{ row: 1, before: ['C1', 'N.', '2020/01/15'], after: ['C1', 'North', '2020-01-15'] }, { row: 4, before: ['C4', ' West ', '2020-01-01'], after: ['C4', 'West', '2020-01-01'] }],
      setAside: [{ row: 3, values: ['C3', 'Mars', ''], reason: 'unknown_category', column: 'region', proposed: 'East' }, { row: 9, values: ['C1', 'N.', '2020/01/15'], reason: 'exact_duplicate', column: null, proposed: 'same as row 1' }] }, `${URL}/r1/customers`);
    const [changed, aside] = [...page().querySelectorAll('table')].map((t) => [...t.querySelectorAll('tbody tr')].map((r) => [...r.children].map((c) => c.textContent!.replace(/\s+/g, ' ').trim())));
    expect(changed).toEqual([['1', 'C1', 'region', 'N.', 'North', 'N. is short for North'], ['1', 'C1', 'join_date', '2020/01/15', '2020-01-15', 'Year first'],
      ['4', 'C4', 'region', 'West', 'West', 'spaces around the value were removed']]);
    expect(aside[0]).toEqual(['3', 'C3', 'Mars', '(blank)', 'region: a value has no known meaning. The model suggested “East” but wasn’t sure, so it wasn’t used']);
    expect(aside[1][4]).toBe('an exact copy, same as row 1');
    expect(text()).toContain('The first 50 of 95.');
  });

  it('offers another try when the review or its rows can’t be read', async () => {
    http.expectOne(URL).flush(null, { status: 500, statusText: 'x' });
    await settle();
    await click('Try again');
    await answer(review());
    await click('customers');
    http.expectOne(`${URL}/r1/customers`).flush({ detail: 'The stored result couldn’t be found.' }, { status: 409, statusText: 'x' });
    await settle();
    expect(text()).toContain('The stored result couldn’t be found.');
    await click('Try again');
    await answer({ columns: ['customer_id'], limit: 50, changed: [], setAside: [] }, `${URL}/r1/customers`);
    expect(text()).toContain('No value was changed in this file.');
  });
});
