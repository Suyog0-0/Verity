import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Preparation } from './batch-api';
import { PreparationPanel } from './preparation-panel';
import { REPORT, RULES } from './review-panel.fixture';

const URL = '/api/batches/b1/preparation';
const step = (status: string, facts: Record<string, unknown> | null = null, attempt = 1) => ({ status, attempt, finishedAt: null, facts }) as Preparation['steps'][number];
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
    expect(stages()[2]).toContain('In progress');
    expect(stages()[3]).toContain('Not started');
    expect(text()).not.toContain('%');
    await vi.advanceTimersByTimeAsync(4000);
    await answer(run({ status: 'failed', outcomeMessage: 'It broke.', steps: DONE.slice(0, 5) }));
    expect(stages()[3]).toContain('Stopped here');
    expect(text()).toContain('It broke. Your uploaded files are unchanged.');
    await vi.advanceTimersByTimeAsync(60_000); // afterEach fails if it asked again
  });

  it('starts over when a second worker takes the run', async () => {
    await answer(run({ status: 'profiling', attempt: 2, steps: [...DONE.slice(0, 5), step('verifying_inputs', null, 2), step('profiling', null, 2)] }));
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
    http.expectOne('/api/batches/b1/review').flush({ canDecide: true, runs: [] });
  });

  it('offers another try when the status can’t be read', async () => {
    http.expectOne(URL).flush(null, { status: 500, statusText: 'x' });
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    expect(text()).toContain('Try again');
    (fixture.nativeElement as HTMLElement).querySelector('button')!.click();
    await answer(run({}));
  });
});
