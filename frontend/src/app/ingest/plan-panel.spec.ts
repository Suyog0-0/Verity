import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting, TestRequest } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Planned, PlanState, Question, Suggestion, Suggestions } from './plan-api';
import { PlanPanel } from './plan-panel';

const ALLOWED = ['North', 'South', 'Central'];
const mid: Question = { id: 'q1', required: true, answers: [], body: { dataset: 'customers', column: 'region', count: 40, subject: 'spelling', kind: 'single', found: [{ value: 'Mid', count: 40 }],
  title: 'What does “Mid” mean?', why: 'It may only hold three values.', effect: '40 rows get the value you choose.',
  choices: [...ALLOWED.map((v) => ({ value: v, label: v, detail: null, suggested: false })), { value: 'set_aside', label: 'None of these', detail: 'Set these rows aside', suggested: false }] } };
const north: Question = { id: 'q2', required: true, answers: [], body: { dataset: 'customers', column: 'region', count: 12, subject: 'spelling', kind: 'multiple', becomes: 'North', found: [{ value: 'N.', count: 10 }, { value: 'north', count: 2 }],
  title: 'Which of these mean “North”?', why: 'They look like “North”.', effect: 'What you tick becomes “North”.', choices: ['N.', 'north'].map((v) => ({ value: v, label: v, detail: null, suggested: true })) } };
const dates: Question = { id: 'q3', required: false, answers: [], body: { dataset: 'claims', column: 'claim_date', count: 1, subject: 'date', kind: 'single', found: [{ value: '00/00/0000', count: 1 }],
  title: 'Is the day or the month written first?', why: 'Two ways.', effect: 'Read your way.', choices: [{ value: 'DD/MM/YYYY', label: 'Day first', detail: null, suggested: true }, { value: 'MM/DD/YYYY', label: 'Month first', detail: null, suggested: false }, { value: 'set_aside', label: 'I can’t tell', detail: null, suggested: false }] } };
const said = (q: Question, decision: Question['answers'][number]['decision'], says: string, typed: string | null = null): Question => ({ ...q, answers: [{ version: q.answers.length + 1, decision, says, typed, answeredAt: '2026-12-25T10:00:00Z' }, ...q.answers] });
const CENTRAL = said(mid, { map: { Mid: 'Central' } }, '“Mid” becomes Central in 40 rows.');
const version = { version: 1, hash: 'h'.repeat(64), origin: 'answers' as const, createdAt: '2026-12-25T10:00:00Z', decision: null };
const RULE = { detects: 'x', does: 'set the row aside', reason: '', severity: 'low' as const, confidence: 1 };
const PLAN: PlanState['plan'] = { ...version, facts: { rows: { customers: 1000 }, warnings: [{ dataset: 'customers', column: 'age', what: 'values far from the rest', count: 3 }] },
  plan: { inputs: [{ dataset: 'customers', sha256: 'a'.repeat(64) }], rules: [
    { ...RULE, id: 'Q01', origin: 'person', dataset: 'customers', column: 'region', values: ['Mid'], becomes: 'Central', expected: 40 }, { ...RULE, id: 'Q02', origin: 'person', dataset: 'customers', column: 'join_date', formats: ['DD Mon YYYY'], expected: 7 },
    { ...RULE, id: 'S01', origin: 'system', dataset: 'customers', detects: 'age: out of range', expected: 5 }, { ...RULE, id: 'S02', origin: 'system', dataset: 'customers', detects: 'age: missing', expected: 0 }] } };
const state = (change: Partial<PlanState>): PlanState => ({ runId: 'r1', status: 'awaiting_answers', canDecide: true, canAnswer: true, questions: [mid, north, dates], plan: null, versions: [], outputs: [], ...change });
const planned = (change: Partial<PlanState> = {}) => state({ status: 'awaiting_approval', questions: [CENTRAL], plan: PLAN, versions: [version], ...change });

describe('PlanPanel', () => {
  let fixture: ComponentFixture<PlanPanel>;
  let http: HttpTestingController;
  let root: HTMLElement;
  let changed: number;
  const text = () => root.textContent!.replace(/\s+/g, ' ');
  const button = (name: string) => [...root.querySelectorAll('button')].find((b) => b.textContent!.replace(/\s+/g, ' ').trim().startsWith(name))!;
  /** What the API says about suggestions. As in V2: there are none. */
  let suggestions: Partial<Suggestions>;
  const settle = async () => {
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
    const asked = http.match((r) => r.method === 'GET' && r.url === '/api/batches/b1/suggestions');
    asked.forEach((r) => r.flush(suggestions));
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
    http.match('/api/ai/permissions').forEach((r) => r.flush([{ notice: 'n1', purpose: 'cleaning_plan', provider: 'cloudflare', model: 'm', text: 'What is sent.', allowedAt: '2026-12-30T10:00:00Z', first: true, takenBackAt: null, open: true }]));
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };
  const click = async (el: HTMLElement) => { el.click(); await settle(); };
  const post = (path: string): TestRequest => http.expectOne((r) => r.method === 'POST' && r.url === `/api/batches/b1/${path}`);
  const write = (el: HTMLInputElement | HTMLTextAreaElement, value: string) => { el.value = value; el.dispatchEvent(new Event('input')); fixture.detectChanges(); };
  const show = async (s: PlanState) => {
    fixture.componentRef.setInput('status', s.status);
    fixture.detectChanges();
    http.expectOne('/api/batches/b1/plan').flush(s);
    await settle();
  };

  beforeEach(() => {
    HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) { this.open = true; };
    HTMLDialogElement.prototype.close ??= function (this: HTMLDialogElement) { this.open = false; };
    TestBed.configureTestingModule({ imports: [PlanPanel], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PlanPanel);
    root = fixture.nativeElement;
    document.body.append(root);
    changed = 0;
    suggestions = { available: false, status: 'none' };
    fixture.componentInstance.changed.subscribe(() => changed++);
    fixture.componentRef.setInput('batch', 'b1');
  });
  afterEach(() => {
    fixture.destroy();
    http.match('/api/batches/b1/explanations'); // it has its own tests
    http.verify();
  });

  it('says how many questions there are, and opens the first one with nothing chosen', async () => {
    await show(state({}));
    expect(text()).toContain('0 of 3 answered, 2 still needed');
    expect(text()).toContain('Question 1 of 3: customers, region, 40 rows');
    expect(root.querySelectorAll('app-question-form').length).toBe(1);
    expect(root.querySelectorAll('input:checked').length).toBe(0);
    expect(button('Save answer').disabled).toBe(true);
    expect(button('Write the plan').disabled).toBe(true);
    expect(text()).not.toContain('%');
  });

  it('asks which column is which, suggests without choosing, and shows where each column comes from', async () => {
    const column: Question = { id: 'q9', required: true, answers: [], body: { dataset: 'customers', column: 'age', count: 40, subject: 'column', kind: 'single', found: [], title: 'Which column holds age?', why: 'The file has no column called “age”.', effect: 'Only read.',
      choices: [{ value: 'c2', label: 'Years', detail: '40 of 40 rows look like a whole number', suggested: true }, { value: 'c5', label: 'Notes', detail: null, suggested: false }] } };
    await show(state({ questions: [column] }));
    expect(text()).toContain('Verity doesn’t guess which is which');
    expect(text()).toContain('Looks likely');
    expect(root.querySelectorAll('input:checked').length).toBe(0);
    root.querySelector<HTMLInputElement>('input[type=radio]')!.click();
    fixture.detectChanges();
    await click(button('Save answer'));
    const sent = post('questions/q9/answer');
    expect(sent.request.body).toEqual({ decision: { choice: 'c2' }, typed: null });
    const answered = said(column, { choice: 'c2' }, 'The column “Years” is used as age.');
    sent.flush(state({ questions: [answered] }));
    await settle();
    expect(button('Go on with these columns').disabled).toBe(false);

    const rules = [{ ...RULE, id: 'C01', op: 'take_column', origin: 'person' as const, dataset: 'customers' as const, column: 'age', detects: 'the column “Years”', expected: 40 },
      { ...RULE, id: 'Q01', op: 'convert_unit', origin: 'person' as const, dataset: 'customers' as const, column: 'premium', factor: 12, expected: 40 }];
    await show(planned({ questions: [answered], plan: { ...PLAN!, plan: { ...PLAN!.plan, rules, formats: { customers: { kind: 'delimited', separator: ',', records: 40, columns: ['Years', 'Notes'], unused: ['Notes'] } } } } }));
    expect(text()).toContain('Text separated by commas, 40 records. Not used: “Notes”.');
    expect(text()).toContain('the column “Years”');
    expect([root.querySelector('del')!.textContent, root.querySelector('ins')!.textContent]).toEqual(['100', '1200']);
    expect(root.querySelector('h3 + p')!.textContent).not.toContain('Years'); // it isn't listed as something to hold back
  });

  it('shows how a damaged file was read before anything is cleaned: its first rows, and each kind of row that didn’t fit', async () => {
    const reading = { customers: { names: ['Nr', 'Years'], more: 0, records: 30, full: 27, above: 2, named: true, sample: [['C1', '34'], ['C2', '']], notes: { extra: 1, unclear: 2 },
      odd: [{ line: 9, note: 'extra', raw: 'C7;34;moved', values: ['C7', '34'] }, { line: 12, note: 'unclear', raw: 'nobody knows', values: ['', ''] }] } };
    await show(planned({ plan: { ...PLAN!, facts: { ...PLAN!.facts, reading }, plan: { ...PLAN!.plan, formats: { customers: { kind: 'delimited', separator: ';', records: 30, columns: ['Nr', 'Years'], unused: [], uneven: 3 } } } } }));
    expect(text()).toContain('27 of 30 records fit the columns by themselves. 2 lines above the names of the columns aren’t used.');
    expect([...root.querySelectorAll('app-glimpse')[0].querySelectorAll('tr')].map((r) => [...r.children].map((c) => c.textContent!.trim()))).toEqual([['Nr', 'Years'], ['C1', '34'], ['C2', '(blank)']]);
    expect(text()).toContain('not in a column: 1 row.');
    expect(text()).toContain('Line 12: nobody knows');
    expect(root.querySelectorAll('app-glimpse').length).toBe(2); // none for a row that nobody could read
  });

  const meaning: Suggestion = { kind: 'meaning', dataset: 'customers', field: 'region', from: [], values: [{ value: 'Mid', means: 'Central' }, { value: 'N.', means: 'North' }, { value: 'S', means: 'South' }], ask: 'Do these stand for regions?', reason: 'They look like short forms.',
    confidence: 0.8, evidence: ['“Mid” is in 40 of 100 rows'], uses: [{ question: 'q1', decision: { map: { Mid: 'Central' } } }, { question: 'q2', decision: { map: { 'N.': 'North', north: 'North' } } }], unused: ['S'], warning: null, alike: null };
  const NONE = { failure: null, provider: 'fake', left: 3, withheld: [], items: [] };

  it('shows nothing about AI while there is none, also when the API is older than the website', async () => {
    await show(state({}));
    expect(root.querySelector('app-suggestions')!.textContent!.trim()).toBe('');
    expect(text()).not.toMatch(/suggest/i);
    await show(planned());
    expect(root.querySelector('app-suggestions')).toBeNull(); // no open question, nothing to suggest
  });

  it('asks only when told to, says that a test isn’t AI, and shows why without choosing anything', async () => {
    suggestions = { ...NONE, available: true, status: 'none', provider: null, withheld: ['“Full name” in customers'] };
    await show(state({}));
    expect(text()).toContain('though no filter finds everything');
    button('Suggest answers')!.focus();
    await click(button('Suggest answers'));
    const sent = post('suggestions');
    expect(sent.request.body).toEqual({ runId: 'r1' });
    sent.flush({ ...NONE, available: true, status: 'ready', items: [meaning, { ...meaning, kind: 'unclear', uses: [], unused: [], values: [], evidence: [], confidence: null, ask: 'What is zone 7?', reason: 'Two readings fit.' },
      { ...meaning, kind: 'answer', field: 'age', from: ['Value 1'], values: [], uses: [], unused: [], alike: ['Value 2'] }] });
    await settle();
    expect(text()).toContain('Take this back'); // also once there are suggestions
    expect(text()).toContain('No AI was asked');
    expect(document.activeElement!.id).toBe('suggestions'); // the pressed button is gone
    expect(text()).toContain('80% sure by its own estimate. Nobody measured this.');
    expect(text()).toContain('“Mid” is in 40 of 100 rows');
    expect(text()).toContain('Verity has no question about S');
    expect(text()).toContain('Not clear: What is zone 7?');
    expect(text().match(/This is a guess/g)!.length).toBe(1);
    expect(text()).toContain('exactly the same about Value 2');
    expect(root.querySelectorAll('input:checked').length).toBe(0);
  });

  const CHECK = 'The name says more than age, and that can change what it means. Look at your file before you use it.';
  const column = (check: string | null) => ({ ...meaning, kind: 'answer' as const, field: 'age', from: ['Age at signup'], values: [], unused: [], uses: [meaning.uses[0]], reason: 'Its name can mean age.', check });

  it('asks the person to look if the name of a suggested column says more than the field', async () => {
    suggestions = { ...NONE, available: true, status: 'ready', items: [column(CHECK)] };
    await show(state({}));
    expect(text()).toContain(CHECK);
    expect(text()).toContain('Verity can’t tell whether one is right');
    expect(button('Use this answer')).toBeUndefined();
    expect(root.querySelectorAll('input:checked').length).toBe(0); // nothing is chosen before the person presses it
    await click(button('I looked, use this answer'));
    post('questions/q1/answer').flush(state({}));
    await settle();
  });

  it('shows no such warning where Verity has no doubt of its own', async () => {
    suggestions = { ...NONE, available: true, status: 'ready', items: [column(null)] };
    await show(state({}));
    expect(text()).toContain('Its name can mean age.');
    expect(text()).not.toContain('Look at your file');
    expect(button('Use this answer')).toBeDefined();
  });

  it('claims nothing about a column while AI is off', async () => {
    suggestions = { ...NONE, available: false, status: 'none', items: [column(CHECK)] };
    await show(state({}));
    expect(text()).not.toContain('Its name can mean age.');
    expect(text()).not.toContain(CHECK);
  });

  it('says so if everything stays in Verity, and offers no request', async () => {
    suggestions = { ...NONE, available: true, status: 'kept_back', provider: null, left: 0, withheld: ['2 other values of region in customers'] };
    await show(state({}));
    expect(text()).toContain('Nothing was sent. You can answer them yourself.');
    expect(text()).toContain('2 other values of region in customers');
    expect(button('Suggest answers')).toBeUndefined();
  });

  it('uses one suggestion for a whole group through the ordinary answers, and never replaces one the person gave', async () => {
    suggestions = { ...NONE, available: true, status: 'ready', items: [meaning] };
    await show(state({}));
    await click(button('Use these 2 answers'));
    const first = post('questions/q1/answer');
    expect(first.request.body).toEqual({ decision: { map: { Mid: 'Central' } }, typed: null });
    first.flush(state({ questions: [CENTRAL, north, dates] }));
    await settle();
    const second = post('questions/q2/answer');
    expect(second.request.body).toEqual({ decision: { map: { 'N.': 'North', north: 'North' } }, typed: null });
    second.flush(state({ questions: [CENTRAL, said(north, { map: { 'N.': 'North', north: 'North' } }, 'Both become North.'), dates] }));
    await settle();
    expect(text()).toContain('You have answered this.');
    expect(text()).toContain('2 of 3 answered');

    await show(planned());
    await show(state({ questions: [said(mid, { map: { Mid: 'South' } }, 'South.'), north, dates]}));
    await click(button('Use this answer')); // only the open one is left
    post('questions/q2/answer').flush(state({}));
    await settle();
  });

  it('says why there are no suggestions, and stops offering them at the limit', async () => {
    suggestions = { ...NONE, available: true, status: 'failed', failure: 'invalid_response', left: 1 };
    await show(state({}));
    expect(text()).toContain('didn’t pass Verity’s checks');
    await click(button('Try again'));
    post('suggestions').flush({ ...NONE, available: true, status: 'failed', failure: 'timed_out', left: 0 });
    await settle();
    expect(text()).toMatch(/It took too long. You can answer the questions yourself.\s*Suggestions can’t be made again/);
    expect(button('Try again')).toBeUndefined();
  });

  it('says that nothing was sent when the privacy check stopped it', async () => {
    suggestions = { ...NONE, available: true, status: 'failed', failure: 'not_cleared', left: 1 };
    await show(state({}));
    expect(text()).toContain('Verity sent nothing, because its own privacy check stopped the request.');
  });

  it('asks how a file is laid out before anything else', async () => {
    await show(state({ questions: [{ id: 'q8', required: true, answers: [], body: { dataset: 'claims', column: 'layout', count: 4, subject: 'format', kind: 'single', found: [], title: 'How is the claims file laid out?', why: 'x', effect: 'x',
      choices: [{ value: '0', label: 'Values are separated by a comma', detail: '4 records', suggested: false }, { value: '1', label: 'Values are separated by a semicolon', detail: '2 records', suggested: false }] } }] }));
    expect(text()).toContain('Verity doesn’t guess which is right');
    expect(text()).not.toContain('Looks likely');
    expect(button('Read it this way').disabled).toBe(true);
    root.querySelectorAll<HTMLInputElement>('input[type=radio]')[1].click();
    fixture.detectChanges();
    await click(button('Save answer'));
    const sent = post('questions/q8/answer');
    expect(sent.request.body.decision).toEqual({ choice: '1' });
    sent.flush(state({ questions: [] }));
    await settle();
  });

  it('saves a choice and moves the keyboard to the next question', async () => {
    await show(state({}));
    root.querySelectorAll<HTMLInputElement>('input[type=radio]')[2].click();
    fixture.detectChanges();
    await click(button('Save answer'));
    const sent = post('questions/q1/answer');
    expect(sent.request.body).toEqual({ decision: { map: { Mid: 'Central' } }, typed: null });
    sent.flush(state({ questions: [CENTRAL, north, dates] }));
    await settle();
    expect(text()).toContain('1 of 3 answered, 1 still needed');
    expect(text()).toContain('“Mid” becomes Central in 40 rows.');
    expect(document.activeElement?.textContent).toContain('Which of these mean “North”?');
  });

  it('sends every value of a question with several, ticked or not', async () => {
    await show(state({ questions: [CENTRAL, north, dates] }));
    expect(button('None of these').disabled).toBe(false);
    root.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
    fixture.detectChanges();
    await click(button('Save answer'));
    const sent = post('questions/q2/answer');
    expect(sent.request.body.decision).toEqual({ map: { 'N.': 'North', north: null } });
    sent.flush(state({ questions: [CENTRAL, said(north, sent.request.body.decision, 'ok'), dates] }));
    await settle();
    // Only the optional one is left, so the answers can be handed over.
    await click(button('Write the plan'));
    post('questions/submit').flush(state({ status: 'queued' }));
    await settle();
    expect(changed).toBe(1);
  });

  it('shows how a typed answer is read before anything is saved', async () => {
    await show(state({}));
    const field = root.querySelector<HTMLInputElement>('#typed-q1')!;
    write(field, 'Treat Mid as Middle');
    await click(button('Check my answer'));
    post('questions/q1/read').flush({ decision: null, says: '“Middle” isn’t a value this column may hold.' });
    await settle();
    expect(text()).toContain('“Middle” isn’t a value');
    expect(field.getAttribute('aria-invalid')).toBe('true');
    expect(button('Yes, save')).toBeUndefined();

    write(field, 'Treat Mid as Central throughout this dataset.');
    await click(button('Check my answer'));
    post('questions/q1/read').flush({ decision: { map: { Mid: 'Central' } }, says: '“Mid” becomes Central in 40 rows.' });
    await settle();
    expect(text()).toContain('Verity reads this as: “Mid” becomes Central in 40 rows.');
    await click(button('Yes, save'));
    const sent = post('questions/q1/answer');
    expect(sent.request.body).toEqual({ decision: { map: { Mid: 'Central' } }, typed: 'Treat Mid as Central throughout this dataset.' });
    sent.flush(state({ questions: [CENTRAL, north, dates] }));
    await settle();
  });

  it('labels the plan as a preview, with examples, counts and what is held back', async () => {
    await show(planned());
    expect(text()).toContain('This is a preview. Nothing has been cleaned yet.');
    expect(text()).toContain('1,000');
    expect(text()).toContain('Before: Mid → After: Central');
    expect(text()).toContain('For example Before: 03 Apr 2020 → After: 2020-04-03');
    expect(text()).toContain('Up to 7 values'); // one that isn't in the calendar is held back instead
    expect(text()).toContain('customers: age: out of range');
    expect(text()).toContain('1 more check that found nothing so far');
    expect(text()).toContain('3 values far from the rest');
  });

  it('says what was found in each column, what a step loses, and who decided it', async () => {
    const plan = { ...PLAN!, facts: { ...PLAN!.facts, found: { customers: { age: { bad_format: 6, out_of_range: 1 }, region: { untidy: 4 } } } }, plan: { ...PLAN!.plan, rules: [
      { ...RULE, id: 'S01', origin: 'system' as const, dataset: 'customers' as const, column: 'region', op: 'tidy_text', expected: 4 },
      { ...RULE, id: 'Q01', origin: 'person' as const, dataset: 'customers' as const, column: 'join_date', op: 'parse_dates', formats: ['YYYY-MM-DD hh:mm'], loses: 'A time of day beside the date is dropped.', expected: 2 }] } };
    await show(planned({ plan }));
    expect(text()).toContain('customers, age6 aren’t in the usual form, 1 is impossible');
    expect(text()).toContain('customers, region4 have characters nobody can see');
    expect(text()).toContain('Verity’s fixed rule');
    expect(text()).toContain('2020-04-03 14:30 → After: 2020-04-03A time of day beside the date is dropped.');
    expect(text()).toContain('None that could be found in advance'); // taking away a hidden character holds nothing back
    expect(text()).not.toContain('What no cleaning step can read yet');
    await show(state({}));
    await show(planned({ plan: { ...plan, facts: { ...plan.facts, found: {}, wanted: [{ dataset: 'claims', column: 'claim_date', shape: '9aa Aaa 9999', count: 2 }] } } }));
    expect(text()).toContain('No column had a problem.');
    expect(text()).toContain('claims, claim_date9aa Aaa 99992 values');
  });

  it('shows what had been suggested beside the plan, says that a test isn’t AI, and what became of it', async () => {
    await show(planned());
    expect(text()).not.toMatch(/suggest/i); // a plan of V2
    const a = { answer: 1, reason: 'It looks like a short form.', confidence: 0.8, evidence: ['“Mid” is in 40 of 100 rows'] };
    const suggested = [{ id: 's1', provider: 'fake', model: 'fake-1', answers: [
      { ...a, key: 'k1', says: '“Mid” becomes Central.', outcome: 'used' as const, rules: ['Q01'] }, { ...a, key: 'k2', says: '“N.” becomes South.', outcome: 'changed' as const, rules: [] }],
      notes: [{ kind: 'warning' as const, dataset: 'customers' as const, column: 'age', says: 'looks_wrong', reason: 'Some ages are 200.', evidence: [] }] }];
    await show(state({})); // the page asks again when the state changes
    await show(planned({ plan: { ...PLAN!, plan: { ...PLAN!.plan, suggested } } }));
    expect(text()).toContain('No AI was asked');
    expect(text()).toContain('You gave this answer. It became step Q01. The model was 80% sure by its own estimate.');
    expect(text()).toContain('You answered differently, and only your answer counts.');
    expect(text()).toContain('Looks wrong');
    await show(state({}));
    await show(planned({ plan: { ...PLAN!, plan: { ...PLAN!.plan, suggested: [{ ...suggested[0], provider: 'other', model: 'm-1' }] } } }));
    expect(text()).toContain('Suggested by m-1');
    expect(text()).not.toContain('No AI was asked');
  });

  it('says before the approval, and for as long as the plan is shown, that an answer was only a guess', async () => {
    const a = { key: 'customers.age:column', answer: 1, says: 'The column “Value 1” is used as age.', reason: 'Whole numbers.', confidence: 0.9, evidence: ['Value 1: 40 of 40 rows look like a whole number'], alike: ['Value 2'], outcome: 'used' as const, rules: ['Q01'] };
    const plan = (...answers: Planned['answers']) => ({ ...PLAN!, plan: { ...PLAN!.plan, suggested: [{ id: 's1', provider: 'other', model: 'm-1', answers, notes: [] }] } });
    await show(planned({ plan: plan(a) }));
    expect(text()).toContain('One answer is the same as a suggestion that was only a guess');
    expect(text()).toContain('What Verity measured is exactly the same for Value 2');
    expect(text()).toContain('Compare the columns in your file before you approve.');
    expect(text()).toContain('only a guess: age in customers. Approve only if you compared'); // also in the last dialog
    await show(state({ status: 'loaded', plan: plan(a) })); // later, and after a reload
    expect(text()).toContain('The column “Value 1” is used as age.');
    expect(text()).not.toContain('before you approve');
    await show(planned({ plan: plan({ ...a, outcome: 'changed' }, { ...a, key: 'k2', alike: [] }) }));
    expect(text()).not.toContain('only a guess'); // the person decided otherwise, or the facts did tell them apart
    expect(text()).toContain('90% sure');
    await show(state({}));
    await show(planned({ plan: plan({ ...a, confidence: 0 }) })); // nobody asked the model how sure it is
    expect(text()).not.toContain('% sure');
  });

  it('approves the version and fingerprint on screen', async () => {
    await show(planned());
    await click(button('Approve this plan'));
    await click(button('Approve version 1'));
    const sent = post('plan');
    expect(sent.request.body).toEqual({ runId: 'r1', version: 1, hash: version.hash, decision: 'approved', comment: '' });
    sent.flush(planned({ status: 'queued', versions: [{ ...version, decision: { decision: 'approved', comment: null, decidedAt: version.createdAt, invalidatedBy: null } }] }));
    await settle();
    expect(changed).toBe(1);
    expect(button('Approve this plan')).toBeUndefined();
  });

  it('needs a reason to reject a plan or to send it back', async () => {
    await show(planned());
    await click(button('Ask for changes'));
    expect(button('Open the questions').disabled).toBe(true);
    root.querySelector('#return-note')!.dispatchEvent(new Event('blur'));
    await settle();
    expect(root.querySelector('#return-note')!.getAttribute('aria-invalid')).toBe('true');
    expect(root.querySelector('#return-note-why')!.textContent).toContain('Write a few words first');
    write(root.querySelector('#return-note')!, 'Mid is South');
    await click(button('Open the questions'));
    const sent = post('plan');
    expect(sent.request.body).toMatchObject({ decision: 'revision_requested', comment: 'Mid is South' });
    sent.flush(planned({ status: 'awaiting_answers', versions: [{ ...version, decision: { decision: 'revision_requested', comment: 'Mid is South', decidedAt: version.createdAt, invalidatedBy: null } }] }));
    await settle();
    expect(text()).toContain('You asked for another version: “Mid is South”');
  });

  it('warns that a changed answer withdraws the plan, and names the rule it replaces', async () => {
    await show(planned());
    await click(button('Change'));
    expect(text()).toContain('Saving a different answer withdraws this plan and replaces its rule Q01.');
    expect(root.querySelectorAll<HTMLInputElement>('input[type=radio]')[2].checked).toBe(true);
  });

  it('offers no change where nothing was asked, and no button to someone who may not approve', async () => {
    await show(planned({ questions: [] }));
    expect(button('Ask for changes')).toBeUndefined();
    fixture.componentRef.setInput('status', 'other');
    fixture.detectChanges();
    http.expectOne('/api/batches/b1/plan').flush(planned({ canDecide: false }));
    await settle();
    expect(button('Approve this plan')).toBeUndefined();
    expect(text()).toContain('isn’t on the list of people who can approve');
  });

  it('says why something was refused and reads the plan again', async () => {
    await show(planned());
    await click(button('Approve version'));
    post('plan').flush({ detail: 'The batch or its plan has changed since you opened it.' }, { status: 409, statusText: 'x' });
    await settle();
    http.expectOne('/api/batches/b1/plan').flush(planned({ plan: { ...PLAN!, version: 2 } }));
    await settle();
    expect(root.querySelector('[role=alert]')!.textContent).toContain('has changed since you opened it');
    expect(button('Approve version 2')).toBeTruthy();
  });

  it('lists every version with what was decided and why it no longer counts', async () => {
    await show(planned({ versions: [{ ...version, version: 2 }, { ...version, decision: { decision: 'approved', comment: 'Fine', decidedAt: version.createdAt, invalidatedBy: 'answer_changed' } }] }));
    expect(text()).toContain('Versions of the plan (2)');
    expect(text()).toContain('Approved, then withdrawn because an answer changed');
  });

  it('shows nothing for a batch from before there were plans, and offers another try after an error', async () => {
    await show(state({ status: 'loaded', questions: [] }));
    expect(root.querySelector('section')).toBeNull();
    fixture.componentRef.setInput('status', 'x');
    fixture.detectChanges();
    http.expectOne('/api/batches/b1/plan').flush(null, { status: 500, statusText: 'x' });
    await settle();
  });

  const OUTPUT: PlanState['outputs'][number] = { planVersion: 1, hash: 'd'.repeat(64), createdAt: '2026-12-26T10:00:00Z', decision: null, manifest: {
    transformationVersion: 't'.repeat(64), changes: { Q01: 38 }, empty: { customers: { age: 2 } }, checks: [{ check: 'customers.every_row_counted', passed: true }], files: [{ name: 'customers.clean.csv', sha256: 'f'.repeat(64) }],
    totals: { customers: { received: 1000, clean: 990, set_aside: 8, duplicates: 2, reasons: { missing: 3, out_of_range: 5 } } } } };
  const cleaned = (change: Partial<PlanState> = {}) => planned({ status: 'awaiting_output_review', canAnswer: false, outputs: [OUTPUT], ...change });
  /** The changed rows, which are shown first, with the counts of the file. */
  const rows = (masked: boolean) => ({ flush: (page: object) => {
    const asked = http.match((r) => r.url === '/api/batches/b1/review/r1/customers' && r.params.has('masked') === masked);
    expect(asked.map((r) => r.request.params.get('show'))).toEqual(['changed']); // one answer has both the rows and the counts
    asked.forEach((r) => r.flush(page));
  } });
  const PAGE = { columns: ['customer_id', 'region'], page: 1, pageSize: 50, total: 1, counts: { unchanged: 990, changed: 0, setAside: 8, duplicate: 2, changedValues: 0 }, rows: [{ row: 1, kind: 'changed', before: ['•••', 'Mid'], after: ['•••', 'Central'], reason: null, column: null, proposed: null }] };

  it('shows the cleaned result in numbers and hides the values nobody has to judge', async () => {
    await show(cleaned());
    rows(true).flush(PAGE);
    await settle();
    expect(text()).toContain('customers1,00082990');
    expect(text()).toContain('Mid → Central38 values');
    expect(text()).toContain('customers: a value is impossible5');
    expect(text()).toContain('age: 2 clean rows have no value');
    expect(text()).toContain('region: “Mid” becomes Central, from your answer (rule Q01)');
    expect(text()).toContain('d'.repeat(64));
    expect(root.querySelectorAll('input:checked').length).toBe(0);
    await click(button('Show every value'));
    rows(false).flush(PAGE);
    await settle();
    expect(button('Hide them again')).toBeDefined();
  });

  it('approves exactly the result on screen, and only after a second press', async () => {
    await show(cleaned());
    rows(true).flush(PAGE);
    await click(button('Approve this result'));
    await click(button('Approve result'));
    const sent = post('output');
    expect(sent.request.body).toEqual({ runId: 'r1', hash: OUTPUT.hash, decision: 'approved', comment: '' });
    sent.flush(cleaned({ status: 'queued', canAnswer: true, outputs: [{ ...OUTPUT, decision: { decision: 'approved', comment: null, decidedAt: '2026-12-26T10:05:00Z', invalidatedBy: null } }] }));
    await settle();
    expect(changed).toBe(1);
    expect(text()).toContain('Cleaned result: approved');
    expect(button('Approve this result')).toBeUndefined();
  });

  it('needs a reason to reject or return a result, and offers changes only if there are answers', async () => {
    await show(cleaned());
    rows(true).flush(PAGE);
    await click(button('Reject'));
    expect(button('Reject result').disabled).toBe(true);
    write(root.querySelector<HTMLTextAreaElement>('#output-return')!, 'Mid is North');
    await click(button('Open the questions'));
    const sent = post('output');
    expect(sent.request.body.decision).toBe('revision_requested');
    sent.flush(cleaned({ status: 'awaiting_answers', canAnswer: true, outputs: [{ ...OUTPUT, decision: { decision: 'revision_requested', comment: 'Mid is North', decidedAt: '2026-12-26T10:05:00Z', invalidatedBy: null } }] }));
    await settle();
    expect(text()).toContain('You asked for another version: “Mid is North”');
  });

  it('leaves the decision to people on the list', async () => {
    await show(cleaned({ canDecide: false, questions: [] }));
    rows(true).flush(PAGE);
    await settle();
    expect(button('Approve this result')).toBeUndefined();
    expect(text()).toContain('isn’t on the list');
  });
});
