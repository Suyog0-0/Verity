import { HttpClient } from '@angular/common/http';
import { AiPermission } from '../ingest/ai-permission';
import { HttpErrorResponse } from '@angular/common/http';
import { DeferBlockBehavior, DeferBlockState, TestBed } from '@angular/core/testing';
import { concat, from, map, NEVER, Observable, of, Subject, throwError } from 'rxjs';
import { vi } from 'vitest';
import { AgentAnswer, AskAnswer, AskApi, AskEvent, AskStep } from './ask-api';
import { AskPage } from './ask-page';

const column = (name: string, type: 'number' | 'text', decimals = 0, unit: '%' | '' = '') => ({ name, type, decimals, unit });
const step = (stage: AskStep['stage'], state: AskStep['state']): AskEvent => ({ step: { stage, state } });
const answer = (change: Partial<AskAnswer> = {}): AskAnswer => ({
  question: 'Claims by region?', answered: true, unclear: false, headline: 'Claims is highest for North, at 1,200, and lowest for South, at 7.', explanation: 'Counts the claims.',
  keyNumbers: [{ label: 'Highest claims', value: 1200, of: 'North', text: '1,200' }, { label: 'Lowest claims', value: 7, of: 'South', text: '7' }], chart: null,
  columns: [column('claim_year', 'number'), column('total_claims', 'number')], rows: [[2025, 1200], [2024, null]],
  truncated: false, sql: 'select 1', followUps: ['How many are paid?'], ...change,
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

  it('asks an example, shows the answer, its table and query, then a follow-up', async () => {
    const { api, page, press, text } = await show(async () => answer());
    await press('average claim amount by age group');
    expect(api).toHaveBeenCalledWith('What is the average claim amount by age group?', undefined);
    expect(page.querySelector('h2')!.textContent).toContain('highest for North, at 1,200');
    expect([...page.querySelectorAll('td')].map((c) => c.textContent)).toEqual(['2025', '1,200', '2024', '–']);
    expect(page.querySelector('details')!.open).toBe(false);
    expect(text()).toContain('No AI model was used.');
    expect(text()).not.toContain('Try one of these');
    await press('How many are paid?');
    expect(api).toHaveBeenLastCalledWith('How many are paid?', undefined);
  });

  it('sends how the last answer was read, so that a follow-up can go on from it, also after a question without an answer', async () => {
    const read = (read: string) => ({ read, calculation: [], how: '', limits: [] });
    const results = [answer({ detail: read('Number of claims by region') }), answer({ answered: false, followUps: ['By gender?'] }), answer()];
    const { api, press } = await show(async () => results.shift()!);
    await press('average claim amount by age group');
    await press('How many are paid?');
    await press('By gender?');
    expect(api.mock.calls.map((call) => (call as unknown[])[1])).toEqual([undefined, 'Number of claims by region', 'Number of claims by region']);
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
    expect(api.mock.calls).toEqual([['How many claims?', undefined]]);
    expect(page.querySelector('[role=status]')!.textContent).toContain('Working out the answer');
    finish(answer());
    await settle();
    expect(text()).not.toContain('Working out the answer');
  });

  const stages = (page: HTMLElement) => [...page.querySelectorAll('.stage-word')].map((w) => w.textContent!.trim());

  it('shows only what the API reported, and can be stopped', async () => {
    const { page, press, text } = await follow(() => concat(of(step('read', 'active'), step('read', 'done'), step('check', 'active')), NEVER));
    await press('average claim');
    expect(stages(page)).toEqual(['Done', 'Now', 'Waiting', 'Waiting']);
    expect(text()).toContain('Preparing a safe query');
    await press('Stop');
    expect(text()).toContain('Try one of these');
    expect(page.querySelector('.stages')).toBeNull();
    expect(page.querySelector('textarea')!.value).toContain('average claim'); // nothing has to be typed again
    expect(document.activeElement === page.querySelector('textarea') || !page.isConnected).toBe(true);
  });

  it('leaves no stage running after a failure', async () => {
    const steps = [step('read', 'active'), step('read', 'done'), step('check', 'active'), step('check', 'done'), step('plan', 'active')];
    const { page, press } = await follow(() => concat(of(...steps), throwError(() => new HttpErrorResponse({ status: 504, error: { detail: 'That took too long.' } }))));
    await press('average claim');
    expect(stages(page)).toEqual(['Done', 'Done', 'Failed', 'Not reached']);
    expect(page.querySelector('[role=alert]')!.textContent).toContain('That took too long.');
  });

  it('asks which meaning is right, as buttons the keyboard reaches, and asks the chosen one', async () => {
    const choices = ['Average premium with start date in 2024', 'Average premium with end date in 2024'];
    const results = [answer({ answered: false, unclear: true, headline: 'Which do you mean?', explanation: '', keyNumbers: [], columns: [], rows: [], sql: null, followUps: choices }), answer()];
    const { api, page, press, text } = await show(async () => results.shift()!);
    await press('average claim');
    expect(text()).toContain('Choose a meaning');
    expect(text()).toContain('No query was run.');
    expect(page.querySelector('table, details')).toBeNull();
    expect(page.querySelector('[role=status]')!.textContent).toContain('2 choices follow');
    expect([...page.querySelectorAll('li button')].map((b) => b.textContent!.trim())).toEqual(choices);
    await press(choices[1]);
    expect(api).toHaveBeenLastCalledWith(choices[1], undefined);
    expect(document.activeElement).toBe(page.querySelector('textarea')); // the chosen button is gone
    expect(text()).not.toContain('Choose a meaning');
  });

  it('says when the data cannot answer, without a table or a query', async () => {
    const { page, press, text } = await show(async () => answer({ answered: false, headline: 'The data has no agents.', explanation: '', keyNumbers: [], columns: [], rows: [], sql: null }));
    await press('average claim');
    expect(text()).toContain('The data has no agents.');
    expect(text()).toContain('doesn’t guess');
    expect(page.querySelector('table, details')).toBeNull();
  });

  it('explains an answer in parts: how it was read, what was worked out, and what it doesn’t say', async () => {
    const detail = { read: 'Total premium by region', calculation: [{ label: 'Data', text: 'Policies' }, { label: 'Measure', text: 'Total annual premium' }], how: 'Verity added up the annual premium.', limits: ['Not proof of payment.'] };
    const { page, press, text } = await show(async () => answer({ detail }));
    await press('average claim');
    expect(text()).toContain('Verity read this as: Total premium by region.');
    expect([...page.querySelectorAll('dt, dl dd')].map((e) => e.textContent)).toEqual(['Data', 'Policies', 'Measure', 'Total annual premium']);
    expect([...page.querySelectorAll('h3')].map((h) => h.textContent)).toEqual(['How it was worked out', 'What to keep in mind']);
    expect(text()).toContain('Not proof of payment.');
    expect(text()).not.toContain('Counts the claims.'); // the same in one text, for an older API
  });

  it('gives each kind of refusal its own title', async () => {
    const results = (['missing', 'calculation', 'conflict', undefined] as const).map((reason) => answer({ answered: false, headline: 'Because.', reason, keyNumbers: [], columns: [], rows: [], sql: null, followUps: ['How many are paid?'] }));
    const { page, press } = await show(async () => results.shift()!);
    const titles = [];
    for (const label of ['average claim', 'How many are paid?', 'How many are paid?', 'How many are paid?']) {
      await press(label);
      titles.push(page.querySelector('h2')!.textContent);
    }
    expect(titles).toEqual(['Not in the loaded data: Because.', 'Not something Verity works out: Because.', 'Those limits rule each other out: Because.', 'No answer to that: Because.']);
  });

  it('shows the API’s own message on failure and can try again', async () => {
    let fail = true;
    const { page, press, api } = await show(async () => {
      if (fail) throw new HttpErrorResponse({ status: 503, url: '/api/ask', error: { detail: 'The database can’t be reached.' } });
      return answer();
    });
    await press('average claim');
    expect(page.querySelector('[role=alert]')!.textContent).toContain('The database can’t be reached.');
    fail = false;
    await press('Try again');
    expect(api).toHaveBeenCalledTimes(2);
    expect(page.querySelector('[role=alert]')).toBeNull();
  });

  it('says why a question is refused, and offers to change it instead of asking again', async () => {
    const { page, press, api, text } = await show(async () => {
      throw new HttpErrorResponse({ status: 400, url: '/api/ask', error: { code: 'question_refused', detail: 'It seems to name an exact day.' } });
    });
    expect(text()).toContain('It isn’t sent to an AI model.');
    await press('average claim');
    expect(page.querySelector('[role=alert]')!.textContent).toContain('Please change the question');
    expect(text()).toContain('It seems to name an exact day.');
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
      expect(await tell(step('read', 'active'))).toContain('Understanding the question');
      expect(await tell(step('read', 'done'), step('check', 'active'), step('check', 'done'), step('plan', 'active'), step('plan', 'done'), step('run', 'active'))).toContain('Running the query');
      expect(await pass(44)).not.toContain('may be lost');
      expect(await pass(1)).toContain('the connection may be lost');
      [...page.querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Stop')!.click();
      await pass(0);
      expect(page.textContent).toContain('Stopped. Your question is still here.');
      expect(events.observed).toBe(false);
      const timers = vi.getTimerCount();
      fixture.destroy();
      expect([vi.getTimerCount(), cleared.mock.calls.length > 0]).toEqual([timers, true]); // the clock had stopped already
    });
  });

  // ---------- The Ask agent ----------
  const given = (change: Partial<AgentAnswer> = {}): AgentAnswer => ({
    question: 'Did claims go up?', outcome: 'answered', headline: 'Number of claims rose by 10.9%, from 138 (in 2024) to 153 (in 2025).',
    evidence: [{ id: 'r1', result: answer({ question: 'Number of claims with claim date in 2024' }) }], calculations: [{ id: 'r3', says: 'Change from r1 to r2', value: '10.9%' }],
    choices: [], notes: ['Two groups share the first place.'], sent: ['record: claims', 'compare: rise'], provider: 'cloudflare', ...change,
  });
  const ALLOWED: AiPermission = { notice: 'n1', purpose: 'ask', provider: 'cloudflare', model: 'm', text: 'What is sent.', allowedAt: '2026-12-30T10:00:00Z', first: true, takenBackAt: null, open: true };
  async function agent(reply: () => Observable<AgentAnswer>, mayAskAi = true) {
    const ask = vi.fn(() => of({ answer: answer({ question: 'Did claims go up?', answered: false, headline: 'Verity can’t place a word.', columns: [], rows: [], sql: null, followUps: [], mayAskAi }) }));
    const askAi = vi.fn(reply);
    TestBed.configureTestingModule({ imports: [AskPage], providers: [{ provide: AskApi, useValue: { ask, askAi } }, { provide: HttpClient, useValue: { get: () => of([ALLOWED]) } }], deferBlockBehavior: DeferBlockBehavior.Manual });
    const fixture = TestBed.createComponent(AskPage);
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    const press = async (label: string) => {
      [...page.querySelectorAll('button')].find((b) => b.textContent!.includes(label))!.click();
      await fixture.whenStable();
    };
    await press('average claim');
    return { ask, askAi, page, press, text: () => page.textContent!.replace(/\s+/g, ' ') };
  }

  it('asks an AI only when a person presses the button, and shows where each number comes from', async () => {
    const { askAi, page, press, text } = await agent(() => of(given()));
    expect(askAi).not.toHaveBeenCalled();
    expect(text()).toContain('never your own words, your limits (a region, an age or a date) or any number from your data');
    [...page.querySelectorAll<HTMLElement>('app-ask-agent button')].find((b) => b.textContent!.includes('Ask AI'))!.focus();
    await press('Ask AI');
    expect(askAi.mock.calls).toEqual([['Did claims go up?']]);
    expect(document.activeElement!.id).toBe('agent'); // the pressed button is gone
    for (const part of ['rose by 10.9%', '[r1]Number of claims with claim date in 2024', 'Change from r1 to r2', 'Two groups share the first place.', 'What the AI was given', 'compare: rise']) expect(text()).toContain(part);
    expect(page.querySelectorAll('app-ask-agent td').length).toBeGreaterThan(0);
    expect(text()).toContain('Take this back'); // also after the answer
    expect(text()).not.toContain('Simulated');
    expect(text()).not.toContain('No AI was asked');
  });

  it('never shows the words of a test program as those of an AI', async () => {
    const { press, text } = await agent(() => of(given({ provider: 'fake' })));
    await press('Ask AI');
    expect(document.activeElement!.id).toBe('question'); // somebody who went on writing stays there
    expect(text()).toContain('Simulated answer');
    expect(text()).toContain('No AI was asked.');
    expect(text()).not.toContain('An AI chose');
  });

  it('says that no AI was asked when Verity ended the question itself', async () => {
    for (const change of [{ outcome: 'unclear' as const, choices: ['Number of claims by region'] }, { outcome: 'refused' as const }, { outcome: 'unavailable' as const }]) {
      const { press, text } = await agent(() => of(given({ evidence: [], calculations: [], notes: [], sent: [], provider: null, ...change })));
      await press('Ask AI');
      expect(text()).toContain('No AI was asked, and nothing was sent.');
      expect(text()).not.toContain('What the AI was given');
      TestBed.resetTestingModule();
    }
  });

  it('doesn’t call an answer of the fixed rules one of an AI', async () => {
    const { press, text } = await agent(() => of(given({ sent: [], provider: null })));
    await press('Ask AI');
    for (const part of ['rose by 10.9%', 'No AI was asked, and nothing was sent.', 'Verity’s fixed rules chose these queries']) expect(text()).toContain(part);
    expect(text()).not.toContain('An AI chose');
  });

  it('has no button for an AI when the API doesn’t offer one', async () => {
    const { text } = await agent(() => of(given()), false);
    expect(text()).not.toContain('Ask AI');
  });

  it('lets a person choose a meaning, or try again after a failure', async () => {
    const replies = [throwError(() => new HttpErrorResponse({ status: 429, error: { detail: 'Too many questions.' } })), of(given({ outcome: 'unclear', headline: 'Choose one.', evidence: [], calculations: [], choices: ['Number of claims by region'] }))];
    const { ask, page, press } = await agent(() => replies.shift()!);
    await press('Ask AI');
    expect(page.querySelector('app-ask-agent > section > [role=alert]')!.textContent).toContain('Too many questions.');
    await press('Ask AI');
    expect(page.querySelector('app-ask-agent')!.textContent).not.toContain('What the numbers are');
    await press('Number of claims by region');
    expect(ask).toHaveBeenLastCalledWith('Number of claims by region', undefined);
  });
});
