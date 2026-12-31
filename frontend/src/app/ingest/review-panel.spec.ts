import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ReviewRows, ReviewRun } from './review-api';
import { ReviewPanel } from './review-panel';
import { REPORT, RULES } from './review-panel.fixture';

const URL = '/api/batches/b1/review';
type Load = ReviewRun['loads'][number];
const load = (change: Partial<Load>): Load => ({ status: 'queued', attempt: 0, counts: null, message: null, createdAt: '2026-12-22T10:00:00Z', finishedAt: null, ...change });
const review = (change: Partial<ReviewRun> = {}, canDecide = true) => ({ canDecide, runs: [
  { id: 'r1', revision: 3, current: true, finishedAt: '2026-12-22T09:00:00Z', decision: null, comment: null, decidedAt: null, loads: [], ...change } as ReviewRun] });
const approved = (...loads: Load[]) => review({ decision: 'approved', decidedAt: '2026-12-22T10:00:00Z', loads });
const ROWS: ReviewRows = { columns: ['customer_id', 'region', 'join_date'], page: 1, pageSize: 50, total: 120,
  counts: { unchanged: 85, changed: 5, setAside: 29, duplicate: 1, changedValues: 7 }, rows: [
    { row: 1, kind: 'changed', before: ['C1', 'N.', '2020/01/15'], after: ['C1', 'North', '2020-01-15'], reason: null, column: null, proposed: null },
    { row: 2, kind: 'unchanged', before: ['C2', 'West', '2020-01-01'], after: ['C2', 'West', '2020-01-01'], reason: null, column: null, proposed: null },
    { row: 3, kind: 'set_aside', before: ['C3', 'Mars', ''], after: null, reason: 'unknown_category', column: 'region', proposed: 'East' },
    { row: 4, kind: 'changed', before: ['C4', ' West ', '2020-01-01'], after: ['C4', 'West', '2020-01-01'], reason: null, column: null, proposed: null },
    { row: 5, kind: 'set_aside', before: ['C5', 'West', '03/04/2020'], after: null, reason: 'bad_format', column: 'join_date', proposed: null },
    { row: 9, kind: 'duplicate', before: ['C1', 'N.', '2020/01/15'], after: null, reason: 'exact_duplicate', column: null, proposed: 'same as row 1' }] };

describe('ReviewPanel', () => {
  let fixture: ComponentFixture<ReviewPanel>;
  let http: HttpTestingController;
  let loaded = 0;
  const page = () => fixture.nativeElement as HTMLElement;
  const text = () => page().textContent!.replace(/\s+/g, ' ');
  const chip = () => page().querySelector('app-status-chip')!.textContent!.trim();
  const words = (b: Element) => [...b.querySelectorAll('app-doing > :not(.invisible)')].map((l) => l.textContent).join('') || b.textContent!; // a button at work shows other words
  const button = (name: string) => [...page().querySelectorAll('button')].find((b) => words(b).trim() === name);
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
  const rowsUrl = `${URL}/r1/customers`;
  /** The first answer about the review makes the panel count each file's rows, once. */
  const start = async (body: object, rows = ROWS) => {
    await answer(body);
    await answer(rows, rowsUrl);
  };
  const table = () => [...page().querySelectorAll('.rows tbody tr')].map((r) => [...r.children].map((c) => c.textContent!.replace(/\s+/g, ' ').trim()));

  beforeEach(() => {
    vi.useFakeTimers();
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) { this.open = true; };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) { this.open = false; };
    TestBed.configureTestingModule({ imports: [ReviewPanel], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(ReviewPanel);
    fixture.componentRef.setInput('batch', 'b1');
    fixture.componentRef.setInput('report', REPORT);
    fixture.componentRef.setInput('rules', RULES);
    loaded = 0;
    fixture.componentInstance.loaded.subscribe(() => loaded++);
    fixture.detectChanges();
  });
  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
    http.match('/api/batches/b1/explanations'); // it has its own tests
    http.verify();
  });

  it('adds up the rows, gives reasons, and waits for a decision', async () => {
    expect(text()).toContain('Loading review…');
    await start(review());
    expect(chip()).toBe('Awaiting review');
    expect(text()).toContain('5,030 rows received = 4,935 clean + 65 set aside + 30 exact copies removed');
    expect(text()).toContain('7 values in 5 rows were rewritten, counting removed spaces. All 60 quality checks passed'); // the rules alone would say 270
    expect(text().indexOf('40: a required value is missing')).toBeLessThan(text().indexOf('25: a value is impossible'));
    expect(text()).toContain('N., Nth → North');
    for (const print of ['aaa111', 'bbb222', 'ccc333', 'ddd444']) expect(text()).toContain(print);
    await vi.advanceTimersByTimeAsync(60_000); // nothing changes by itself, so afterEach fails if it asked again
  });

  it('approves only after confirming, sends exactly the result on screen, and follows the load to the end', async () => {
    await start(review());
    await click('Approve');
    expect(text()).toContain('4,935 customers will be loaded. The 65 rows set aside won’t.');
    http.expectNone({ method: 'POST' });
    await type('approve-note', 'Looks right');
    await click('Approve and load');
    expect(button('Saving…')!.disabled).toBe(true);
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
    await start(review());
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
    await start(approved(load({ status: 'failed', message: 'It clashed. Nothing was loaded.' })));
    expect(chip()).toBe('Loading failed');
    expect(text()).toContain('It clashed. Nothing was loaded.');
    await click('Try the load again');
    const again = approved(load({ createdAt: '2026-12-22T11:00:00Z' }), load({ status: 'failed' }));
    expect(await answer(again, '/api/batches/b1/load/retry', 'POST')).toEqual({ revision: 3 });
    await answer(again);
    expect(chip()).toBe('Approved');
  });

  it('offers no decision to someone who isn’t on the list', async () => {
    await start(review({}, false));
    expect(text()).toContain('isn’t on the list of people who can approve');
    expect(button('Approve') ?? button('Reject')).toBeUndefined();
  });

  it('shows a refusal and keeps the buttons', async () => {
    await start(review());
    await click('Approve');
    await click('Approve and load');
    http.expectOne({ url: URL, method: 'POST' }).flush({ detail: 'The batch has changed since you opened it.' }, { status: 409, statusText: 'x' });
    await settle();
    expect(page().querySelector('[role=alert] .notice')!.textContent).toContain('The batch has changed');
    expect(chip()).toBe('Awaiting review');
    expect(button('Approve')).toBeDefined();
  });

  it('shows what became of every row, with original values beside the prepared ones', async () => {
    await start(review());
    await click('customers'); // already here, so nothing is asked again
    expect(table()).toEqual([
      ['1', 'Changed', 'C1', 'Original: N. Prepared: North', 'Original: 2020/01/15 Prepared: 2020-01-15', 'region: N. is short for North (the model’s suggestion, medium severity). join_date: the same date, written as YYYY-MM-DD'],
      ['2', 'Unchanged', 'C2', 'West', '2020-01-01', ''],
      ['3', 'Set aside', 'C3', 'Mars', '(blank)', 'region: a value has no known meaning. The model suggested “East” but wasn’t sure, so it wasn’t used'],
      ['4', 'Changed', 'C4', 'Original: West Prepared: West', '2020-01-01', 'region: spaces around the value were removed'],
      ['5', 'Set aside', 'C5', 'West', '03/04/2020', 'join_date: this date can’t be read with certainty, so it wasn’t guessed'],
      ['9', 'Copy removed', 'C1', 'N.', '2020/01/15', 'an exact copy, same as row 1']]);
    expect(page().querySelectorAll('del')[2].textContent).toBe(' West ');
    for (const name of ['All 120', 'Unchanged 85', 'Changed 5', 'Set aside 29', 'Copy removed 1']) expect(button(name)).toBeDefined();
  });

  it('goes through the pages and narrows to one kind, keeping the old rows until the new ones arrive', async () => {
    await start(review());
    await click('customers');
    expect(text()).toContain('Rows 1 to 50 of 120');
    await click('Previous'); // there is none, so afterEach fails if it asked
    await click('Next');
    expect(table().length).toBe(6);
    expect(text()).toContain('Getting these rows…');
    expect(page().querySelector('.rows')!.getAttribute('aria-busy')).toBe('true');
    await answer({ ...ROWS, page: 2 }, `${rowsUrl}?page=2`);
    expect(text()).toContain('Rows 51 to 100 of 120');
    expect(page().querySelector('.rows')!.getAttribute('aria-busy')).toBe('false');
    await answer({ ...ROWS, page: 3 }, `${rowsUrl}?page=3`); // whoever turns pages gets the next one ahead of time
    await click('Previous');
    expect(text()).toContain('Rows 1 to 50 of 120'); // been there, so nothing is asked again
    await click('Next');
    await click('Next');
    expect(text()).toContain('Rows 101 to 120 of 120');
    await click('Unchanged 85');
    await answer({ ...ROWS, total: 85, rows: [ROWS.rows[1]] }, `${rowsUrl}?show=unchanged`);
    expect(button('Unchanged 85')!.getAttribute('aria-pressed')).toBe('true');
    expect(text()).toContain('Rows 1 to 50 of 85');
    await click('Next');
    await answer({ ...ROWS, total: 85, page: 2, rows: [ROWS.rows[1]] }, `${rowsUrl}?show=unchanged&page=2`);
    expect(text()).toContain('Rows 51 to 85 of 85');
    await click('Next');
    await click('Copy removed 1');
    await answer({ ...ROWS, total: 0, rows: [] }, `${rowsUrl}?show=duplicate`);
    expect(text()).toContain('No rows of this kind');
  });

  it('goes straight to a typed page, and never past the last one', async () => {
    const box = () => page().querySelector<HTMLInputElement>('[aria-label=Pages] input')!;
    const go = async (typed: string) => {
      box().value = typed;
      box().dispatchEvent(new Event('change'));
      await settle();
    };
    await start(review(), { ...ROWS, total: 60_000 });
    expect(text()).toContain('of 1,200');
    await go(' 1,150 ');
    await answer({ ...ROWS, total: 60_000, page: 1150 }, `${rowsUrl}?page=1150`);
    await answer({ ...ROWS, total: 60_000, page: 1151 }, `${rowsUrl}?page=1151`);
    expect(text()).toContain('Rows 57,451 to 57,500 of 60,000');
    expect(box().value).toBe('1150');
    for (const nonsense of ['abc', '', '-3']) {
      await go(nonsense); // afterEach fails if it asked
      expect(box().value).toBe('1150');
    }
    await go('99999');
    await answer({ ...ROWS, total: 60_000, page: 1200 }, `${rowsUrl}?page=1200`);
    expect(box().value).toBe('1200');
  });

  it('shows the whole text of a row that couldn’t be put into columns, and credits no model with it', async () => {
    await start(review(), { ...ROWS, rows: [{ row: 7, kind: 'set_aside', before: ['', '', ''], after: null, reason: 'unread', column: null, proposed: 'nobody knows' }] });
    expect(table()).toEqual([['7', 'Set aside', '(blank)', '(blank)', '(blank)', 'its values can’t be put into columns without guessing. The original says: “nobody knows”']]);
  });

  it('gets the next page once someone points at the button, and asks again for one that failed', async () => {
    await start(review());
    button('Next')!.dispatchEvent(new Event('pointerenter'));
    http.expectOne(`${rowsUrl}?page=2`).flush('', { status: 502, statusText: 'x' });
    await settle();
    expect(text()).toContain('Rows 1 to 50 of 120'); // nobody asked for it yet, so its failure isn't theirs to read
    expect(page().querySelector('[role=alert] .notice')).toBeNull();
    await click('Next');
    await answer({ ...ROWS, total: 100, page: 2 }, `${rowsUrl}?page=2`);
    expect(text()).toContain('Rows 51 to 100 of 100');
  });

  it('opens each of the three files', async () => {
    const one = REPORT.datasets.customers!;
    fixture.componentRef.setInput('report', { ...REPORT, datasets: { customers: one, policies: one, claims: one } });
    await answer(review());
    http.expectNone(`${URL}/r1/policies`); // the file in view comes first
    for (const d of ['customers', 'policies', 'claims']) {
      expect(text()).toContain('Counting the changed values…');
      await answer({ ...ROWS, rows: [{ ...ROWS.rows[1], before: [d, '', ''], after: [d, '', ''] }] }, `${URL}/r1/${d}`);
    }
    expect(text()).toContain('21 values in 15 rows were rewritten');
    for (const d of ['claims', 'customers', 'policies']) {
      await click(d);
      expect(table()[0][2]).toBe(d);
    }
  });

  it('lists every rule of the final plan with its recorded severity, and says what happens to unclear dates', async () => {
    await start(review());
    expect(text()).toContain('Cleaning rules (3, plan version 2)');
    expect(text()).not.toContain('AI suggestions');
    fixture.componentRef.setInput('report', { ...REPORT, modelSkipped: 'AI suggestions are turned off for batch preparation.' });
    fixture.detectChanges();
    expect(text()).toContain('AI suggestions are turned off for batch preparation.');
    const rules = [...page().querySelectorAll('details')][0].querySelectorAll('li');
    expect([...rules].map((r) => r.querySelector('.tag')!.textContent)).toEqual(['medium severity', 'low severity', 'high severity']);
    expect(rules[0].textContent).toContain('N., Nth → North');
    expect(rules[0].textContent).toContain('N. is short for North. 150 values, suggested by the model with 90% confidence.');
    expect(rules[1].textContent).toContain('was not guessed or corrected: its row was set aside with its original values. 120 values');
    expect(text()).not.toContain('Second means month-first');
    expect(rules[2].textContent).toContain('set the row aside with its original values.');
  });

  it('never credits the model with a spelling a person approved in advance', async () => {
    const [first, ...others] = REPORT.changes;
    const mine = { ...first, origin: 'approved' as const, reason: 'spelling from approved list x v1', severity: 'low' as const, confidence: 1 };
    await start(review());
    fixture.componentRef.setInput('report', { ...REPORT, changes: [mine, ...others] });
    fixture.componentRef.setInput('rules', [mine]);
    await settle();
    await click('customers');
    expect(table()[0][5]).toContain('region: spelling from approved list x v1 (approved in advance, low severity).');
    expect(text()).toContain('rule M01, approved in advance for this file only, not suggested by the model.');
  });

  it('credits a person’s own answers to them, never to the model', async () => {
    const mine = REPORT.changes.map((r, i) => ({ ...r, id: `Q0${i + 1}`, origin: 'person' as const, reason: 'your answer', confidence: 1 }));
    await start(review());
    fixture.componentRef.setInput('report', { ...REPORT, changes: mine });
    fixture.componentRef.setInput('rules', mine);
    await settle();
    await click('customers');
    expect(table()[0][5]).toBe('region: “N.” becomes North, from your answer (rule Q01). join_date: the same date, written as YYYY-MM-DD, from your answer (rule Q02)');
    expect(text()).not.toContain('suggested by the model');
  });

  it('tells an approved date rule apart from the model’s date rule on the same column', async () => {
    const [region, model] = REPORT.changes;
    const mine = { ...model, id: 'D01', origin: 'approved' as const, formats: ['Mon DD, YYYY'], reason: 'date format from approved list x v2', confidence: 1, changed: 69 };
    const [first] = ROWS.rows;
    await start(review(), { ...ROWS, rows: [{ ...first, before: ['C1', 'North', 'Jan 05, 2021'], after: ['C1', 'North', '2021-01-05'] }, first] });
    fixture.componentRef.setInput('report', { ...REPORT, changes: [region, mine, model] });
    fixture.componentRef.setInput('rules', [mine]);
    await settle();
    await click('customers');
    expect(table()[0][4]).toBe('Original: Jan 05, 2021 Prepared: 2021-01-05');
    expect(table()[0][5]).toBe('join_date: the same date, written as YYYY-MM-DD (rule D01, date format from approved list x v2, low severity)');
    expect(table()[1][5]).toContain('join_date: the same date, written as YYYY-MM-DD');
    expect(table()[1][5]).not.toContain('D01');
    expect(text()).toContain('69 values, rule D01, date format from approved list x v2, approved in advance for this file only, not suggested by the model.');
  });

  it('offers another try when the review or its rows can’t be read', async () => {
    http.expectOne(URL).flush(null, { status: 500, statusText: 'x' });
    await settle();
    await click('Try again');
    await answer(review());
    const missing = () => http.expectOne(rowsUrl).flush({ detail: 'The stored result couldn’t be found.' }, { status: 409, statusText: 'x' });
    missing();
    await settle();
    expect(text()).toContain('The changed values couldn’t be counted.');
    await click('customers');
    missing();
    await settle();
    expect(text()).toContain('The stored result couldn’t be found.');
    await click('Try again');
    await answer(ROWS, rowsUrl);
    expect(table().length).toBe(6);
    expect(text()).toContain('7 values in 5 rows');
  });

  it('keeps following a load after a check that failed, and says that it may be out of date', async () => {
    await start(approved(load({ status: 'loading', attempt: 1 })));
    await vi.advanceTimersByTimeAsync(4000);
    http.expectOne(URL).flush(null, { status: 503, statusText: 'x' });
    await settle();
    expect(text()).toContain('may be out of date');
    await vi.advanceTimersByTimeAsync(4000);
    await answer(approved(load({ status: 'loaded', attempt: 1, finishedAt: '2026-12-22T10:05:00Z', counts: {} })));
    expect(chip()).toBe('Loaded');
    expect(text()).not.toContain('may be out of date');
  });
});
