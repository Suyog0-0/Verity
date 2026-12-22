import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Preparation } from './batch-api';
import { PreparationPanel } from './preparation-panel';

const URL = '/api/batches/b1/preparation';
const step = (status: string, facts: Record<string, unknown> | null = null, attempt = 1) => ({ status, attempt, finishedAt: null, facts }) as Preparation['steps'][number];
const run = (change: Partial<Preparation>): Preparation => ({ status: 'queued', attempt: 1, outcomeMessage: null, finishedAt: null, steps: [], report: null, ...change });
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

  it('adds up the rows, gives reasons, and says nothing was approved', async () => {
    await answer(run({ status: 'ready_for_review', steps: DONE, report: {
      totals: { received: 5030, clean: 4935, set_aside: 65, duplicates: 30 },
      datasets: { customers: { received: 5030, clean: 4935, set_aside: 65, duplicates: 30, reasons: { out_of_range: 25, missing: 40 } } },
      changes: [{ changed: 150 }, { changed: 120 }], suspicious: [], repairs: 1 } }));
    expect(stages().every((s) => s.includes('Done'))).toBe(true);
    expect(stages()[2]).toContain('25 rules frozen, with ideas from test-model. 1 idea not used');
    expect(stages()[4]).toContain('All 60 checks passed');
    expect(text()).toContain('Repaired once');
    expect(text()).toContain('5,030 rows received = 4,935 clean + 65 set aside + 30 exact copies removed');
    expect(text()).toContain('270 values were rewritten');
    expect(text().indexOf('40: a required value is missing')).toBeLessThan(text().indexOf('25: a value is impossible'));
    expect(text()).toContain('Nothing has been approved or loaded.');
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
