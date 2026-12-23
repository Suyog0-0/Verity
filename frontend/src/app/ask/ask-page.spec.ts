import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import { AskAnswer, AskApi } from './ask-api';
import { AskPage } from './ask-page';

const answer = (change: Partial<AskAnswer> = {}): AskAnswer => ({
  question: 'Claims by region?', answered: true, headline: 'Claims is highest for North, at 1,200, and lowest for South, at 7.', explanation: 'Counts the claims.',
  keyNumbers: [{ label: 'Highest claims', value: 1200, of: 'North' }, { label: 'Lowest claims', value: 7, of: 'South' }], chart: null,
  columns: [{ name: 'claim_year', type: 'number' }, { name: 'total_claims', type: 'number' }], rows: [[2025, 1200], [2024, null]],
  truncated: false, sql: 'select 1', followUps: ['How many are paid?'], model: 'gemini-test', ...change,
});

describe('AskPage', () => {
  async function show(ask: (q: string) => Promise<AskAnswer>) {
    const api = vi.fn(ask);
    TestBed.configureTestingModule({ imports: [AskPage], providers: [{ provide: AskApi, useValue: { ask: api } }] });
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
    return { api, page, press, settle, text: () => page.textContent!.replace(/\s+/g, ' ') };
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
    const results = [answer({ headline: '1 row', keyNumbers: [], columns: [{ name: 'region', type: 'text' }], rows: [['North']] }),
      answer({ headline: 'Claims: 42', keyNumbers: [{ label: 'Claims', value: 42, of: null }], columns: [{ name: 'claims', type: 'number' }], rows: [[42]] })];
    const { page, press } = await show(async () => results.shift()!);
    await press('average claim amount by age group');
    expect(page.querySelector('td')!.textContent!.trim()).toBe('North');
    await press('How many are paid?');
    expect(page.querySelector('td')).toBeNull();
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

  it('warns when the result was cut short', async () => {
    const { press, text } = await show(async () => answer({ truncated: true }));
    await press('average claim');
    expect(text()).toContain('Only the first 2 rows');
  });
});
