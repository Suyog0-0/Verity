import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Preparation } from './batch-api';
import { PreparationPanel } from './preparation-panel';
import { REPORT, RULES } from './review-panel.fixture';

const URL = '/api/batches/b1/preparation';
const step = (status: string, facts: Record<string, unknown> | null = null) => ({ status, finishedAt: null, facts }) as Preparation['steps'][number];
const run = (change: Partial<Preparation>): Preparation => ({ status: 'queued', attempt: 1, outcomeMessage: null, finishedAt: null, steps: [], report: null, rules: null, planVersion: null, ...change });
const DONE = [step('verifying_inputs'), step('profiling', { rows: 17952, problems: 745 }), step('generating_rules', { rules: 25, refused: 1, model: 'test-model' }), step('plan_frozen'),
  step('executing'), step('validating_outputs', { checks: 60, failed: 1 }), step('repairing'), step('plan_frozen'), step('executing'), step('validating_outputs', { checks: 60, failed: 0 }), step('storing')];

describe('PreparationPanel', () => {
  let fixture: ComponentFixture<PreparationPanel>;
  let http: HttpTestingController;
  const text = () => (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ');
  const stages = () => [...(fixture.nativeElement as HTMLElement).querySelectorAll('ol > li')].map((li) => li.textContent!.replace(/\s+/g, ' ').trim());

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({ imports: [PreparationPanel], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(PreparationPanel);
    fixture.componentRef.setInput('batch', 'b1');
    fixture.detectChanges();
  });
  afterEach(() => {
    fixture.destroy();
    vi.useRealTimers();
    http.match((r) => /\/(review|plan|explanations)/.test(r.url)); // asked for along the way, and only some tests answer them
    http.verify();
  });
  const answer = async (body: Preparation) => {
    http.expectOne(URL).flush(body);
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
  };

  it('says nothing is running until a worker picks the batch up', async () => {
    await answer(run({ attempt: 0 }));
    expect(text()).toContain('Nothing is running yet');
    expect(stages().every((s) => s.includes('Not started'))).toBe(true);
  });

  it('shows the recorded stage, without a percentage, and asks again while it can still change', async () => {
    await answer(run({ status: 'generating_rules', steps: DONE.slice(0, 2).concat(step('generating_rules')) }));
    expect(stages()[1]).toContain('17,952 rows, 745 problems found');
    expect(stages()[2]).toContain('In progress'); // no question was asked, so that stage isn't here
    expect(stages()[4]).toContain('Not started');
    expect(text()).not.toContain('%');
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'failed', outcomeMessage: 'It broke.', steps: DONE.slice(0, 5) }));
    expect(stages()[3]).toContain('Stopped here');
    expect(text()).toContain('It broke. Your uploaded files are unchanged.');
    await vi.advanceTimersByTimeAsync(60_000); // afterEach fails if it asked again
  });

  it('shows whose turn it is, and only the stages of a person that this batch needed', async () => {
    const asked = [...DONE.slice(0, 2), step('generating_rules', { questions: 3 })];
    const marks = () => stages().map((s) => s.match(/: (Done|In progress|Your turn|Stopped here|Not started)/)![1]);
    await answer(run({ status: 'awaiting_answers', steps: asked }));
    expect(marks()).toEqual(['Done', 'Done', 'Your turn', 'Not started', 'Not started', 'Not started', 'Not started', 'Not started', 'Not started']);
    expect(stages()[2]).toContain('3 questions');
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'queued', attempt: 0, steps: asked }));
    expect(text()).toContain('Your answers are saved.');
    await vi.advanceTimersByTimeAsync(4000);
    const planned = [...asked, step('generating_rules', { rules: 25, refused: 0 })];
    await answer(run({ status: 'awaiting_approval', steps: planned, planVersion: 1 }));
    expect(marks().slice(2, 6)).toEqual(['Done', 'Done', 'Your turn', 'Not started']);
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'queued', attempt: 0, steps: planned, planVersion: 1, approved: true }));
    expect(marks().slice(2, 6)).toEqual(['Done', 'Done', 'Done', 'Not started']);
    expect(text()).toContain('The plan is approved.');
    await vi.advanceTimersByTimeAsync(4000);
    const cleaned = [...planned, step('checking_approval'), step('executing')];
    await answer(run({ status: 'awaiting_output_review', steps: cleaned, planVersion: 1, approved: true }));
    expect(marks().slice(4)).toEqual(['Done', 'Done', 'Your turn', 'Not started', 'Not started']);
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'queued', attempt: 0, steps: cleaned, planVersion: 1, approved: true, outputApproved: true }));
    expect(marks().slice(4)).toEqual(['Done', 'Done', 'Done', 'Not started', 'Not started']);
    expect(text()).toContain('Nothing is cleaned again.');
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'plan_rejected', steps: planned, planVersion: 1, outcomeMessage: 'You rejected the plan.' }));
    expect(marks()[4]).toBe('Stopped here');
  });

  it('starts over when a second worker takes the run', async () => {
    await answer(run({ status: 'profiling', attempt: 2, steps: [step('verifying_inputs'), step('profiling')] }));
    expect(stages()[1]).toContain('In progress');
    expect(stages()[3]).toContain('Not started');
  });

  it('hands a checked result over to the review', async () => {
    await answer(run({ status: 'ready_for_review', steps: DONE, report: REPORT, rules: RULES, planVersion: 2 }));
    expect(stages().every((s) => s.includes('Done'))).toBe(true);
    // The first plan had 25. Only the one that was used counts.
    expect(stages()[2]).toContain('3 rules frozen in plan version 2, with ideas from test-model. 1 idea not used');
    expect(stages()[4]).toContain('All 60 checks passed');
    expect(text()).toContain('Repaired once');
  });

  it('says that no AI was used', async () => {
    const steps = DONE.map((s) => (s.status === 'generating_rules' ? step('generating_rules', { rules: 3, refused: 0, model: null }) : s));
    const why = 'AI suggestions are turned off for batch preparation.';
    await answer(run({ status: 'ready_for_review', steps, report: { ...REPORT, modelSkipped: why }, rules: RULES, planVersion: 2 }));
    expect(stages()[2]).toContain('3 rules frozen in plan version 2, without AI');
  });

  const REVIEW = '/api/batches/b1/review';
  const reviewed = (finishedAt: string | null) => ({ canDecide: false, runs: [{ id: 'r1', revision: 1, current: true, finishedAt, decision: null, comment: null, decidedAt: null, loads: [] }] });

  it('asks for the review together with the preparation, and only once', async () => {
    http.expectOne(REVIEW).flush(reviewed('2026-12-20T09:58:00Z'));
    await answer(run({ status: 'ready_for_review', steps: DONE, report: REPORT, rules: RULES, planVersion: 2 }));
    await vi.advanceTimersByTimeAsync(0);
    http.expectNone(REVIEW);
    expect(http.match((r) => r.url.includes('/review/r1')).length).toBeGreaterThan(0); // it went straight on to the rows
  });

  it('asks for the review again when the preparation finished after the first answer', async () => {
    http.expectOne(REVIEW).flush(reviewed(null));
    await answer(run({ status: 'ready_for_review', steps: DONE, report: REPORT, rules: RULES, planVersion: 2 }));
    await vi.advanceTimersByTimeAsync(0);
    http.expectOne(REVIEW).flush(reviewed('2026-12-20T09:58:00Z'));
  });

  it('offers another try when the status can’t be read', async () => {
    http.expectOne(URL).flush(null, { status: 500, statusText: 'x' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(text()).toContain('Try again');
    (fixture.nativeElement as HTMLElement).querySelector('button')!.click();
    await answer(run({}));
  });

  it('keeps asking after a check that failed, and says that it may be out of date', async () => {
    await answer(run({ status: 'profiling', steps: DONE.slice(0, 2) }));
    await vi.advanceTimersByTimeAsync(4000);
    http.expectOne(URL).flush(null, { status: 503, statusText: 'x' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(text()).toContain('may be out of date');
    expect(stages()[1]).toContain('In progress'); // the last thing that is known
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'executing', steps: DONE.slice(0, 5) }));
    expect(text()).not.toContain('may be out of date');
  });

  it('never asks again once the page is left, even when an answer was on its way', async () => {
    await answer(run({ status: 'profiling', steps: DONE.slice(0, 2) }));
    await vi.advanceTimersByTimeAsync(4000);
    const asked = http.expectOne(URL);
    fixture.destroy();
    expect(asked.cancelled).toBe(true);
    await vi.advanceTimersByTimeAsync(60_000); // afterEach fails if it asked again
  });
});
