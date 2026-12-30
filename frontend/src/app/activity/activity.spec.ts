import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { ActivityPage } from './activity-page';
import { BatchActivity, Email, EmailDetail, Entry, lasted, merged, Overview, said, Stage, Task, whoDid } from './activity-api';
import { BatchActivityPage } from './batch-activity-page';
import { EmailPageView } from './email-page';
import { EmailsPage } from './emails-page';

const BATCH = 'aaaa1111-0000-4000-8000-000000000000', MAIL = 'eeee2222-0000-4000-8000-000000000000';
const entry = (key: string, more: Partial<Entry> = {}): Entry => ({
  key, at: '2026-12-22T10:00:00Z', startedAt: null, batchId: BATCH, emailId: null, worker: null, type: 'batch_created', status: 'completed', attempt: null, message: null, detail: null, ...more,
});
const task = (more: Partial<Task> = {}): Task => ({ batchId: BATCH, revision: 1, worker: 'prepare', stage: 'executing', state: 'running', since: new Date(Date.now() - 65_000).toISOString(), attempt: 1, retryAt: null, lastActivity: null, message: null, ...more });
const overview = (more: Partial<Overview> = {}): Overview => ({
  workers: [{ name: 'prepare', state: 'running', startedAt: null, seenAt: null }, { name: 'load', state: 'offline', startedAt: null, seenAt: '2026-12-22T10:00:00Z' }, { name: 'email', state: 'unknown', startedAt: null, seenAt: null }],
  tasks: [], emails: {}, ...more,
});
const email = (more: Partial<Email> = {}): Email => ({ id: MAIL, subject: 'Verity: batch aaaa1111 is ready for review', recipient: 'o•••@example.com', batchId: BATCH, type: 'preparation_finished', status: 'queued', attempts: 0, createdAt: '2026-12-22T10:00:00Z', lastAttemptAt: null, nextAttemptAt: null, sentAt: null, problem: null, ...more });

/** Opens a page and answers what it asks, by the start of the address. */
function open<T>(page: Type<T>, inputs: Record<string, string> = {}) {
  TestBed.configureTestingModule({ imports: [page], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] });
  const fixture = TestBed.createComponent(page);
  Object.entries(inputs).forEach(([k, v]) => fixture.componentRef.setInput(k, v));
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => { await new Promise((done) => setTimeout(done)); await fixture.whenStable(); fixture.detectChanges(); };
  return {
    root, http, settle, fixture,
    text: () => root.textContent!.replace(/\s+/g, ' '),
    answer: async (url: string, body: object | null, status = 200) => {
      const request = http.expectOne((r) => r.url === url);
      request.flush(body, { status, statusText: status === 200 ? 'OK' : 'No' });
      await settle();
      return request.request;
    },
    press: async (label: string) => { [...root.querySelectorAll('button')].find((b) => b.textContent!.includes(label))!.click(); await settle(); },
    choose: async (label: string, value: string) => {
      const field = [...root.querySelectorAll('label')].find((l) => l.textContent!.trim().startsWith(label))!.querySelector<HTMLSelectElement>('select, input')!;
      field.value = value; field.dispatchEvent(new Event('change')); await settle();
    },
  };
}

describe('Activity words and merging', () => {
  it('replaces an entry that went on, keeps the order and never shows one twice', () => {
    const old = { entries: [entry('b', { status: 'running', at: '2026-12-22T10:02:00Z' }), entry('a', { at: '2026-12-22T10:01:00Z' })], next: 'older' };
    const all = merged(old, { entries: [entry('c', { at: '2026-12-22T10:04:00Z' }), entry('b', { at: '2026-12-22T10:03:00Z' })], next: 'x' });
    expect(all.entries.map((e) => `${e.key}:${e.status}`)).toEqual(['c:completed', 'b:completed', 'a:completed']);
    expect(all.next).toBe('older');
  });

  it('starts again when so much happened that there would be a gap', () => {
    const newest = { entries: [entry('z')], next: 'x' };
    expect(merged({ entries: [entry('a')], next: null }, newest)).toBe(newest);
  });

  it('writes durations and shows an unknown kind of entry by its name', () => {
    expect([0.4, 12, 184, 3720, 90000].map(lasted)).toEqual(['under 1 s', '12 s', '3 min 4 s', '1 h 2 min', '1 d 1 h']);
    expect(said(entry('a', { type: 'model_call' }))).toBe('model call');
    expect(said(entry('a', { type: 'load_finished', detail: { rows: 1 } }))).toBe('1 new row loaded');
    expect([said, whoDid].map((f) => f(entry('a', { type: 'batch_held' })))).toEqual(['Batch put on hold', 'An administrator']);
    expect(said(entry('a', { type: 'load_finished' }))).toBe('Rows loaded'); // no count was recorded, so none is made up
  });
});

describe('ActivityPage', () => {
  it('says what each worker is doing without calling a quiet one broken', async () => {
    const p = open(ActivityPage);
    expect(p.root.querySelectorAll('.skeleton').length).toBeGreaterThan(0);
    await p.answer('/api/activity/overview', overview({ tasks: [task()], emails: { queued: 2 } }));
    await p.answer('/api/activity', { entries: [entry('a')], next: null });
    expect([...p.root.querySelectorAll('.workers li')].map((l) => l.textContent!.replace(/\s+/g, ' '))).toEqual([
      expect.stringMatching(/Prepare worker.*Running/), expect.stringMatching(/Load worker.*Offline.*Not connected now/), expect.stringMatching(/Email worker.*Unknown.*never reported/)]);
    expect(p.text()).not.toMatch(/crash|broken/i);
    expect(p.root.querySelector('h1')!.textContent).toBe('1 batch in progress');
    expect(p.text()).toMatch(/Clean a copy in an isolated sandbox, for 1 min \d+ s/);
    expect(p.text()).not.toContain('%');
    expect(p.root.querySelector('a[href="/activity/emails?status=queued"]')!.textContent).toContain('2');
    expect(p.text()).toContain('Batch created');
  });

  it('says that a cleaned result waits for its approval', async () => {
    const p = open(ActivityPage);
    await p.answer('/api/activity/overview', overview({ tasks: [task({ state: 'waiting_person', stage: 'approve_output' })] }));
    await p.answer('/api/activity', { entries: [], next: null });
    expect(p.text()).toContain('The cleaned result is waiting for your approval');
  });

  it('explains days that are the wrong way round instead of asking for them', async () => {
    const p = open(ActivityPage, { from: '2026-12-20' });
    await p.answer('/api/activity/overview', overview());
    await p.answer('/api/activity', { entries: [entry('a')], next: null });
    await p.choose('To', '2026-12-10');
    p.http.expectNone('/api/activity');
    expect(p.text()).toContain('The first day is after the last one');
    expect(p.root.querySelectorAll('[aria-invalid=true]')).toHaveLength(2);
    expect(p.root.querySelector('.skeleton')).toBeNull();
    await p.choose('To', '2026-12-21');
    await p.answer('/api/activity', { entries: [entry('a')], next: null });
    expect(p.text()).toContain('Batch created');
  });

  it('keeps what it knows and says so when a check fails', async () => {
    const p = open(ActivityPage);
    await p.answer('/api/activity/overview', { detail: 'The database is away.' }, 503);
    await p.answer('/api/activity', { entries: [entry('a')], next: null });
    expect(p.text()).toContain('Unavailable');
    expect(p.text()).toContain('The database is away.');
    expect(p.text()).toContain('Batch created');
  });

  it('asks for what the filters say, from the address too, and clears them', async () => {
    const p = open(ActivityPage, { worker: 'email', type: 'email_attempt' });
    await p.answer('/api/activity/overview', overview());
    const first = await p.answer('/api/activity', { entries: [], next: null });
    expect([first.params.get('worker'), first.params.get('type')]).toEqual(['email', 'email_attempt']);
    expect(p.text()).toContain('Nothing matches these filters');
    expect([...p.root.querySelectorAll('select')].map((s) => s.value)).toEqual(['email', 'email_attempt', '']);
    await p.choose('To', '2026-12-22');
    const second = await p.answer('/api/activity', { entries: [], next: null });
    expect(second.params.get('to')).toBe(new Date(2026, 11, 23).toISOString()); // the whole of that day, where the reader is
    await p.press('Clear the filters');
    expect((await p.answer('/api/activity', { entries: [], next: null })).params.keys()).toEqual([]);
    expect(p.text()).toContain('Nothing has happened yet');
  });

  it('adds older entries on request', async () => {
    const p = open(ActivityPage);
    await p.answer('/api/activity/overview', overview());
    await p.answer('/api/activity', { entries: [entry('b')], next: 'cursor' });
    await p.press('Show older');
    expect((await p.answer('/api/activity', { entries: [entry('a')], next: null })).params.get('before')).toBe('cursor');
    expect(p.root.querySelectorAll('.log-row').length).toBe(2);
    expect(p.text()).not.toContain('Show older');
  });

  it('stops checking once the page is left', async () => {
    vi.useFakeTimers();
    try {
      const p = open(ActivityPage);
      const answer = (url: string, body: object) => p.http.expectOne(url).flush(body);
      answer('/api/activity/overview', overview({ tasks: [task()] })); answer('/api/activity', { entries: [], next: null }); answer('/api/ai/permissions', []);
      await vi.advanceTimersByTimeAsync(5_100);
      answer('/api/activity/overview', overview({ tasks: [task()] })); answer('/api/activity', { entries: [], next: null }); // once more, and only once
      await vi.advanceTimersByTimeAsync(10);
      p.fixture.destroy();
      await vi.advanceTimersByTimeAsync(60_000);
      p.http.verify();
    } finally { vi.useRealTimers(); }
  });
});

describe('BatchActivityPage', () => {
  const KEYS = ['files', 'verify', 'profile', 'plan', 'clean', 'check', 'repair', 'save', 'review', 'load'];
  const stages = (...states: string[]): Stage[] => KEYS.map((key, i) => ({ key, worker: key === 'load' ? 'load' : i && key !== 'review' ? 'prepare' : null, state: states[i] ?? states.at(-1)!, startedAt: null, finishedAt: null, seconds: states[i] === 'completed' ? 3 : null }));
  const show = async (now: Partial<Task>, ...states: string[]) => {
    const p = open(BatchActivityPage, { id: BATCH });
    const data: BatchActivity = { now: task(now), stages: stages(...states), emails: { sent: 1 }, history: { entries: [entry('a')], next: null } };
    await p.answer(`/api/batches/${BATCH}/activity`, data);
    return p;
  };

  it('shows each stage under whoever does it, and says when you decide', async () => {
    const p = await show({}, 'completed', 'completed', 'completed', 'completed', 'running', 'pending');
    expect(p.root.querySelector('h1')!.textContent).toBe('Clean a copy in an isolated sandbox');
    expect([...p.root.querySelectorAll('.part > h3')].map((h) => h.textContent)).toEqual(['You', 'Prepare worker', 'You', 'Load worker']);
    expect(p.root.querySelectorAll('.stage-row').length).toBe(10);
    expect(p.root.querySelector('[aria-current="step"]')!.textContent).toMatch(/sandbox.*In progress/s);
    expect(p.text()).toContain('on the cleaned result before its final checks');
    expect(p.text()).not.toContain('not built yet');
  });

  it.each([
    ['waiting_person', 'review', 'is-you', 'Waiting for your review', 'Your turn'],
    ['waiting_person', 'approve_output', 'is-you', 'Waiting for you to approve the cleaned result', 'Your turn'],
    ['waiting_worker', 'load', '', 'Waiting for the load worker', 'Waiting for a worker'],
    ['retry_scheduled', 'prepare', '', 'The prepare worker will try again', 'Will try again'],
    ['blocked', 'prepare', 'is-stopped', 'Preparation stopped', 'Stopped'],
    ['failed', 'load', 'is-stopped', 'Loading failed', 'Failed'],
    ['cancelled', 'review', 'is-closed', 'You rejected this result', 'Dropped'],
    ['cancelled', 'approve_output', 'is-closed', 'You rejected this result', 'Dropped'],
    ['completed', 'load', 'is-done', 'Loaded and complete', 'Done'],
    ['on_hold', 'files', 'is-closed', 'On hold', 'On hold'],
  ])('tells %s (%s) apart from the rest', async (state, stage, field, title, word) => {
    const p = await show({ state, stage, worker: stage === 'load' ? 'load' : 'prepare', message: 'Told in words.' }, state, 'not_reached');
    expect(p.root.querySelector('h1')!.textContent).toBe(title);
    expect(p.root.querySelector('.band')!.className.includes('is-') ? p.root.querySelector('.band')!.className : '').toContain(field);
    expect(p.root.querySelector('.stage-row')!.textContent).toContain(word);
    expect(p.root.querySelectorAll('.stage-row')[5].textContent).toContain('Not reached');
  });

  it('says when a batch can’t be read', async () => {
    const p = open(BatchActivityPage, { id: BATCH });
    await p.answer(`/api/batches/${BATCH}/activity`, { detail: 'That batch or upload doesn’t exist.' }, 404);
    expect(p.root.querySelector('[role="alert"]')!.textContent).toContain('doesn’t exist');
  });
});

describe('EmailsPage', () => {
  const list = (emails: Email[], more = {}) => ({ emails, total: emails.length, page: 1, pageSize: 25, counts: { queued: 1, failed: 1, sent: 1 }, ...more });

  it('lists emails with their status in words, and never calls one delivered', async () => {
    const p = open(EmailsPage);
    await p.answer('/api/emails', list([email(), email({ id: 'f', status: 'failed', attempts: 5, problem: 'The mail server took too long to answer.' }), email({ id: 's', status: 'sent', attempts: 1 })]));
    const rows = [...p.root.querySelectorAll('.mail-row')].map((r) => r.textContent!.replace(/\s+/g, ' '));
    expect(rows).toEqual([expect.stringMatching(/Preparation result, to o•••@example.com.*Queued.*0 attempts/), expect.stringMatching(/too long to answer.*Failed.*5 attempts/), expect.stringMatching(/Sent.*1 attempt(?!s)/)]);
    expect(rows.join()).not.toMatch(/delivered/i);
    expect(p.root.querySelector('h1')!.textContent).toBe('1 email couldn’t be sent');
    expect(p.root.querySelector(`.mail-row a[href="/activity/batches/${BATCH}"]`)).toBeTruthy();
  });

  it('filters, searches after a pause, sorts and turns pages', async () => {
    const p = open(EmailsPage);
    Element.prototype.scrollIntoView ??= () => {};
    await p.answer('/api/emails', list([email()], { total: 60 }));
    expect(p.text()).toContain('Page 1 of 3');
    await p.press('Next');
    expect((await p.answer('/api/emails', list([email()], { total: 60, page: 2 }))).params.get('page')).toBe('2');
    await p.press('Failed');
    const request = await p.answer('/api/emails', list([]));
    expect([request.params.get('status'), request.params.has('page')]).toEqual(['failed', false]); // another filter starts at the first page
    expect(p.text()).toContain('No emails match');
    const search = p.root.querySelector<HTMLInputElement>('input[type=search]')!;
    for (const typed of ['re', 'ready']) { search.value = typed; search.dispatchEvent(new Event('input')); }
    await new Promise((done) => setTimeout(done, 350));
    expect((await p.answer('/api/emails', list([]))).params.get('search')).toBe('ready');
    await p.choose('Order', 'attempts');
    expect((await p.answer('/api/emails', list([]))).params.get('sort')).toBe('attempts');
  });

  it('says so when there are none, or when they can’t be read', async () => {
    const p = open(EmailsPage);
    await p.answer('/api/emails', list([], { counts: {} }));
    expect(p.root.querySelector('h1')!.textContent).toBe('No emails yet');
    TestBed.resetTestingModule();
    const q = open(EmailsPage);
    await q.answer('/api/emails', { detail: 'The database is away.' }, 503);
    expect(q.text()).toContain('The database is away.');
  });
});

describe('EmailPageView', () => {
  const detail = (more: Partial<EmailDetail> = {}, mail: Partial<Email> = {}): EmailDetail => ({ email: email(mail), response: null, problemKind: null, canRetry: false, retryNote: 'Verity is still trying by itself.', history: [entry('a', { type: 'email_queued', worker: 'email' })], ...more });
  const FAILED = detail({ canRetry: true, response: 'smtp_timeout', problemKind: 'temporary', retryNote: 'Five more.' }, { status: 'failed', attempts: 5, problem: 'The mail server took too long to answer.' });
  beforeEach(() => { HTMLDialogElement.prototype.showModal ??= () => {}; HTMLDialogElement.prototype.close ??= () => {}; });

  it('offers to send again only when the API allows it, after asking, and once', async () => {
    const p = open(EmailPageView, { id: MAIL });
    await p.answer(`/api/emails/${MAIL}`, FAILED);
    expect(p.text()).toContain('This email couldn’t be sent');
    expect(p.text()).toContain('smtp_timeout');
    p.http.expectNone(`/api/notifications/${MAIL}/requeue`);
    const confirm = [...p.root.querySelectorAll<HTMLButtonElement>('dialog button')].find((b) => b.textContent === 'Send it again')!;
    confirm.click(); confirm.click();
    await p.answer(`/api/notifications/${MAIL}/requeue`, null); // expectOne: the second press sent nothing
    await p.answer(`/api/emails/${MAIL}`, detail());
    expect(p.text()).toContain('Waiting to be sent');
    expect(document.activeElement === p.root.querySelector('h1') || !p.root.isConnected).toBe(true);
  });

  it('explains a refusal instead of hiding it', async () => {
    const p = open(EmailPageView, { id: MAIL });
    await p.answer(`/api/emails/${MAIL}`, FAILED);
    [...p.root.querySelectorAll<HTMLButtonElement>('dialog button')].find((b) => b.textContent === 'Send it again')!.click();
    await p.answer(`/api/notifications/${MAIL}/requeue`, { detail: 'Verity is still trying by itself.' }, 409);
    await p.answer(`/api/emails/${MAIL}`, detail());
    expect(p.root.querySelector('[role="alert"]')!.textContent).toContain('still trying by itself');
  });

  it.each([
    [detail({}, { status: 'sent', attempts: 1 }), 'Accepted by the mail server', /isn’t proof of delivery/],
    [detail({ canRetry: false, problemKind: 'permanent', response: 'recipient_refused (550)', retryNote: 'Refused for good.' }, { status: 'failed', attempts: 5 }), 'This email couldn’t be sent', /Refused for good/],
    [detail({}, { status: 'retry', attempts: 1, problem: 'Cut off.' }), 'Verity will try again', /tries again by itself/],
  ])('has no button when an email can’t be sent again', async (data, title, why) => {
    const p = open(EmailPageView, { id: MAIL });
    await p.answer(`/api/emails/${MAIL}`, data);
    expect(p.root.querySelector('h1')!.textContent).toBe(title);
    expect(p.text()).toMatch(why);
    expect(p.root.querySelector('.band .btn-primary')).toBeNull();
  });
});
