import { TestBed } from '@angular/core/testing';
import { Preparation } from './batch-api';
import { Path, pathOf } from './path';

const run = (status: string, change: Partial<Preparation> = {}): Preparation => ({ status, attempt: 1, outcomeMessage: null, finishedAt: null, steps: [], report: null, rules: null, planVersion: null, ...change });
const step = (status: string, facts: Record<string, number> | null = null) => ({ status, finishedAt: null, facts });
const states = (status: string, r: Preparation | null = null) => pathOf(status, 1, r).steps.map((s) => s.state).join(' ');
const both = { planVersion: 1, approved: true, outputApproved: true };

describe('Path', () => {
  it('puts every state of a batch at its own step, and says whose turn it is', () => {
    expect(states('collecting')).toBe('you later later later later later later later');
    expect(states('ready_for_processing', run('queued'))).toBe('done queued later later later later later later');
    expect(states('awaiting_answers', run('awaiting_answers'))).toBe('done you later later later later later later');
    expect(states('awaiting_approval', run('awaiting_approval'))).toBe('done done you later later later later later');
    expect(states('ready_for_processing', run('executing', { approved: true }))).toBe('done done done working later later later later');
    expect(states('awaiting_output_review', run('awaiting_output_review', { approved: true }))).toBe('done done done done you later later later');
    expect(states('ready_for_review', run('ready_for_review', both))).toBe('done done done done done done you later');
    expect(states('approved', run('ready_for_review', both))).toBe('done done done done done done done queued');
    expect(states('loaded', run('ready_for_review', both))).toBe('done done done done done done done done');
  });

  it('never shows the final checks as started before the cleaned result was approved', () => {
    const waiting = (change: Partial<Preparation>) => pathOf('ready_for_processing', 1, run('queued', change)).at;
    expect(waiting({})).toBe(1);
    expect(waiting({ steps: [step('profiling', { questions: 2 })] })).toBe(2); // the answers are in, so the plan is next
    expect(waiting({ planVersion: 1, approved: true })).toBe(3);
    expect(waiting(both)).toBe(5);
  });

  it('doesn’t claim approvals for a batch from before they existed', () => {
    const { steps } = pathOf('loaded', 1, run('ready_for_review'));
    expect(steps.filter((s) => s.state === 'skipped').map((s) => s.name)).toEqual(['Plan', 'Result']);
    expect(steps[1].about).toContain('Nothing had to be asked');
  });

  it('stops where the work stopped, and says what can be done', () => {
    const failed = pathOf('blocked', 1, run('blocked', { ...both, steps: [step('profiling'), step('validating_outputs')] }));
    expect([failed.at, failed.steps[5].state, failed.steps[5].word, failed.steps[6].state]).toEqual([5, 'stopped', 'Stopped', 'later']);
    expect(failed.next).toContain('revise the batch');
    expect(states('plan_rejected', run('plan_rejected'))).toBe('done done closed later later later later later');
    expect(states('superseded', run('superseded'))).toBe('done stopped later later later later later later');
    expect(pathOf('load_failed', 1, run('ready_for_review', both)).next).toContain('approval still stands');
  });

  it('tells a reopened batch and one on hold from a new one', () => {
    expect([pathOf('collecting', 1, null), pathOf('collecting', 2, null), pathOf('on_hold', 2, null)].map((p) => p.steps[0].word)).toEqual(['Your turn', 'Reopened', 'On hold']);
    expect(pathOf('on_hold', 2, null).next).toContain('an administrator removes the hold');
  });

  it('shows nothing about a finished batch until its preparation has been read', async () => {
    TestBed.configureTestingModule({ imports: [Path] });
    const f = TestBed.createComponent(Path);
    const page = f.nativeElement as HTMLElement;
    f.componentRef.setInput('status', 'awaiting_approval');
    await f.whenStable();
    expect(page.querySelector('[aria-current]')).toBeNull();
    f.componentRef.setInput('run', run('awaiting_approval'));
    await f.whenStable();
    expect(page.querySelector('[aria-current=step]')!.textContent).toContain('Your turn');
    expect(page.textContent).toContain('When you approve, Verity cleans copies');
    expect(page.textContent).not.toContain('Your uploads never change');
    page.querySelector('button')!.click();
    await f.whenStable();
    expect(page.textContent).toContain('Your uploads never change');
  });
});
