import { HttpErrorResponse } from '@angular/common/http';
import { DeferBlockBehavior, DeferBlockState, TestBed } from '@angular/core/testing';
import { concat, from, map, NEVER, Observable, of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { AskAnswer, AskApi, AskEvent, AskStep } from './ask-api';
import { AskPage } from './ask-page';

const column = (name: string, type: 'number' | 'text', decimals = 0, unit: '%' | '' = '') => ({ name, type, decimals, unit });
const step = (stage: AskStep['stage'], state: AskStep['state'], model: string | null = null, note: string | null = null): AskEvent => ({ step: { stage, state, model, provider: model && 'Gemini', note } });
const answer = (change: Partial<AskAnswer> = {}): AskAnswer => ({
  question: 'Claims by region?', answered: true, headline: 'Claims is highest for North, at 1,200, and lowest for South, at 7.', explanation: 'Counts the claims.',
  keyNumbers: [{ label: 'Highest claims', value: 1200, of: 'North', text: '1,200' }, { label: 'Lowest claims', value: 7, of: 'South', text: '7' }], chart: null,
  columns: [column('claim_year', 'number'), column('total_claims', 'number')], rows: [[2025, 1200], [2024, null]],
  truncated: false, sql: 'select 1', followUps: ['How many are paid?'], model: 'gemini-test', ...change,
});

describe('AskPage', () => {
  const show = (ask: (q: string) => Promise<AskAnswer>) => follow((q) => from(ask(q)).pipe(map((a) => ({ answer: a }))));
  async function follow(ask: (q: string) => Observable<AskEvent>) {
    const api = vi.fn(ask);
    TestBed.configureTestingModule({ imports: [AskPage], providers: [{ provide: AskApi, useValue: { ask: api } }], deferBlockBehavior: DeferBlockBehavior.Manual });
    const fixture = TestBed.createComponent(AskPage);
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    const settle = async () => {
      await new Promise((done) => setTimeout(done, 5));
      await fixture.whenStable();
    };
    const press = async (label: string) => {
      [...page.querySelectorAll('button')].find((b) => b.textContent!.includes(label))!.click();
      await settle();
    };
    return { api, fixture, page, press, settle, text: () => page.textContent!.replace(/\s+/g, ' ') };
  }

  it('asks an example, shows the answer, its table, query and model, then a follow-up', async () => {
    const { api, page, press, text } = await show(async () => answer());
    await press('average claim amount by age group');
    expect(api).toHaveBeenCalledWith('What is the average claim amount by age group?');
    expect(page.querySelector('h2')!.textContent).toContain('highest for North, at 1,200');
    expect([...page.querySelectorAll('td')].map((c) => c.textContent)).toEqual(['2025', '1,200', '2024', '–']);
    expect(page.querySelector('details')!.open).toBe(false);
    expect(text()).toContain('gemini-test');
    expect(text()).not.toContain('Try one of these');
    await press('How many are paid?');
    expect(api).toHaveBeenLastCalledWith('How many are paid?');
  });

  it('marks the key numbers, but not a digit that is part of a name', async () => {
    const { page, press } = await show(async () => answer({ headline: 'Claims is highest for 2025-Q2, at 1,200, and lowest for Q7, at 7.' }));
    await press('average claim amount by age group');
    expect([...page.querySelectorAll('mark')].map((m) => m.textContent)).toEqual(['1,200', '7']);
    expect(page.querySelector('h2')!.textContent).toBe('Claims is highest for 2025-Q2, at 1,200, and lowest for Q7, at 7.');
  });

  it('shows a single name, which the headline cannot say, but not a single number twice', async () => {
    const results = [answer({ headline: '1 row', keyNumbers: [], columns: [column('region', 'text')], rows: [['North']] }),
      answer({ headline: 'Claims: 42', keyNumbers: [{ label: 'Claims', value: 42, of: null, text: '42' }], columns: [column('claims', 'number')], rows: [[42]] })];
    const { page, press } = await show(async () => results.shift()!);
    await press('average claim amount by age group');
    expect(page.querySelector('dd')!.textContent!.trim()).toBe('North');
    await press('How many are paid?');
    expect(page.querySelector('td, dd')).toBeNull();
    expect(page.querySelector('h2')!.textContent).toBe('Claims: 42');
  });

  it('sends on Enter once, and says that it is working', async () => {
    let finish = (_: AskAnswer) => {};
    const { api, page, settle, text } = await show(() => new Promise((done) => (finish = done)));
    const box = page.querySelector('textarea')!;
    const enter = async () => {
      box.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', cancelable: true }));
      await settle();
    };
    await enter();
    expect(api).not.toHaveBeenCalled(); // nothing typed
    box.value = ' How many claims? ';
    box.dispatchEvent(new Event('input'));
    await enter();
    await enter();
    expect(api.mock.calls).toEqual([['How many claims?']]);
    expect(page.querySelector('[role=status]')!.textContent).toContain('Working out the answer');
    finish(answer());
    await settle();
    expect(text()).not.toContain('Working out the answer');
  });

  const stages = (page: HTMLElement) => [...page.querySelectorAll('.stage-word')].map((w) => w.textContent!.trim());

  it('shows only what the API reported, with the model that is really asked', async () => {
    const { page, press, text } = await follow(() => concat(of(step('model', 'active', 'gemini-a'), step('model', 'failed', 'gemini-a', 'was overloaded'), step('model', 'active', 'gemini-b')), NEVER));
    await press('average claim');
    expect(stages(page)).toEqual(['Now', 'Waiting', 'Waiting', 'Waiting']);
    expect(text()).toContain('gemini-b (Gemini)');
    expect(page.querySelector('.setback')!.textContent).toBe('gemini-a was overloaded.');
    expect(page.querySelector('[role=status]')!.textContent).toContain('gemini-a was overloaded. Asking gemini-b.');
    await press('Stop');
    expect(text()).toContain('Try one of these');
    expect(page.querySelector('.stages')).toBeNull();
    expect(page.querySelector('textarea')!.value).toContain('average claim'); // nothing has to be typed again
    expect(document.activeElement === page.querySelector('textarea') || !page.isConnected).toBe(true);
  });

  it('starts the stages over when a query is refused, and leaves none running after a failure', async () => {
    const steps = [step('model', 'done', 'gemini-a'), step('check', 'active'), step('check', 'done'), step('plan', 'active'), step('plan', 'failed'), step('model', 'active', 'gemini-a')];
    const { page, press, text } = await follow(() => concat(of(...steps), throwError(() => new HttpErrorResponse({ status: 504, error: { detail: 'That took too long.' } }))));
    await press('average claim');
    expect(stages(page)).toEqual(['Failed', 'Not reached', 'Not reached', 'Not reached']);
    expect(text()).toContain('The database refused a query before running it.');
    expect(page.querySelector('[role=alert]')!.textContent).toContain('That took too long.');
  });

  it('says when the data cannot answer, without a table or a query', async () => {
    const { page, press, text } = await show(async () => answer({ answered: false, headline: 'The data has no agents.', explanation: '', keyNumbers: [], columns: [], rows: [], sql: null }));
    await press('average claim');
    expect(text()).toContain('The data has no agents.');
    expect(text()).toContain('doesn’t guess');
    expect(page.querySelector('table, details')).toBeNull();
  });

  it('shows the API’s own message on failure and can try again', async () => {
    let fail = true;
    const { page, press, api } = await show(async () => {
      if (fail) throw new HttpErrorResponse({ status: 503, url: '/api/ask', error: { detail: 'No AI model is available right now.' } });
      return answer();
    });
    await press('average claim');
    expect(page.querySelector('[role=alert]')!.textContent).toContain('No AI model is available right now.');
    fail = false;
    await press('Try again');
    expect(api).toHaveBeenCalledTimes(2);
    expect(page.querySelector('[role=alert]')).toBeNull();
  });

  it('says that a refused question was not sent, and offers to change it instead of asking again', async () => {
    const { page, press, api, text } = await show(async () => {
      throw new HttpErrorResponse({ status: 400, url: '/api/ask', error: { code: 'question_not_sent', detail: 'This question wasn’t sent to an AI model. Word 3 isn’t one Verity can check.' } });
    });
    expect(text()).toContain('leave out names, ids and exact days');
    await press('average claim');
    expect(page.querySelector('[role=alert]')!.textContent).toContain('Question not sent');
    expect(text()).toContain('Word 3 isn’t one Verity can check.');
    expect(text()).not.toContain('Try again');
    expect(page.querySelector('.stages')).toBeNull();
    await press('Change the question');
    expect(api).toHaveBeenCalledTimes(1);
    expect(page.querySelector('textarea')!.value).toBe('What is the average claim amount by age group?');
  });

  it('keeps the table when the chart cannot be loaded', async () => {
    const { fixture, page, press, text } = await show(async () => answer({ chart: 'bar' }));
    await press('average claim');
    const [chart] = await fixture.getDeferBlocks();
    await chart.render(DeferBlockState.Error);
    expect(text()).toContain('The chart couldn’t be loaded.');
    expect(page.querySelectorAll('td').length).toBe(4);
  });

  it('warns when the result was cut short', async () => {
    const { press, text } = await show(async () => answer({ truncated: true }));
    await press('average claim');
    expect(text()).toContain('Only the first 2 rows');
  });

  describe('while it takes long', () => {
    beforeEach(() => vi.useFakeTimers());
    afterEach(() => vi.useRealTimers());

    it('names what is going on, counts real seconds, and explains a long wait only by what is known', async () => {
      const cleared = vi.spyOn(globalThis, 'clearInterval');
      const events = new Subject<AskEvent>();
      TestBed.configureTestingModule({ imports: [AskPage], providers: [{ provide: AskApi, useValue: { ask: () => events } }], deferBlockBehavior: DeferBlockBehavior.Manual });
      const fixture = TestBed.createComponent(AskPage);
      const page = fixture.nativeElement as HTMLElement;
      const pass = async (seconds: number) => {
        await vi.advanceTimersByTimeAsync(seconds * 1000);
        fixture.detectChanges();
        return page.querySelector('.turning')!.textContent!.replace(/\s+/g, ' ');
      };
      const tell = (...all: AskEvent[]) => { all.forEach((e) => events.next(e)); return pass(0); };
      fixture.detectChanges();
      [...page.querySelectorAll('button')].find((b) => b.textContent!.includes('average claim'))!.click();
      expect(await pass(0)).toContain('Sending your question');
      expect(await pass(9)).toContain('9 seconds so far');
      expect(await pass(0)).not.toContain('busy model'); // no model has been asked yet
      expect(await tell(step('model', 'active', 'gemini-a'))).toContain('Writing the query');
      expect(await pass(0)).toContain('A busy model can need half a minute');
      expect(await tell(step('model', 'failed', 'gemini-a', 'was overloaded'), step('model', 'active', 'gemini-b'))).toContain('Asking another model');
      expect(await pass(44)).not.toContain('may be lost');
      expect(await pass(1)).toContain('the connection may be lost');
      expect(await tell(step('model', 'done', 'gemini-b'), step('check', 'active'), step('check', 'failed'), step('model', 'active', 'gemini-b'))).toContain('Writing the query again');
      expect(await tell(step('model', 'done', 'gemini-b'), step('check', 'active'), step('check', 'done'), step('plan', 'active'), step('plan', 'done'), step('run', 'active'))).toContain('Reading your data');
      expect(await pass(1)).not.toContain('longer than usual');
      [...page.querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Stop')!.click();
      await pass(0);
      expect(page.textContent).toContain('Stopped. Your question is still here.');
      expect(events.observed).toBe(false);
      const timers = vi.getTimerCount();
      fixture.destroy();
      expect([vi.getTimerCount(), cleared.mock.calls.length > 0]).toEqual([timers, true]); // the clock had stopped already
    });
  });
});
