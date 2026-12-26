import { Location } from '@angular/common';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { DestroyRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { BatchApi, BatchStatus, BatchSummary, DATASETS, DatasetSummary } from './batch-api';
import { BatchesPage } from './batches-page';

type State = DatasetSummary['state'] | null; // null: not in the batch
const summary = (id: string, status: BatchStatus = 'collecting', states: State[] = ['missing', 'missing', null]): BatchSummary => ({
  id, status, revision: 1, createdAt: '2026-12-22T10:00:00Z', sealedAt: null,
  datasets: DATASETS.map((dataset, i) => ({ dataset, expected: states[i] !== null, state: states[i] ?? 'missing', waitingFor: i && states[i - 1] !== 'valid' ? [DATASETS[i - 1]] : [],
    file: states[i] === 'valid' || states[i] === 'invalid' ? { fileName: `${id}-${dataset}.csv`, sizeBytes: 2048, rejectReason: states[i] === 'invalid' ? 'The header is missing: age.' : null } : null })),
});

describe('BatchesPage', () => {
  async function show(list: BatchSummary[]) {
    const get = vi.fn();
    TestBed.configureTestingModule({ imports: [BatchesPage], providers: [provideRouter([]), { provide: BatchApi, useValue: { list: async () => list, get } }] });
    const fixture = TestBed.createComponent(BatchesPage);
    const settle = async () => {
      await new Promise((done) => setTimeout(done, 5));
      await fixture.whenStable();
    };
    await settle();
    const page = fixture.nativeElement as HTMLElement;
    const rows = () => [...page.querySelectorAll('li.row-grid')].map((r) => r.textContent!.replace(/\s+/g, ' '));
    const press = async (label: string) => {
      [...page.querySelectorAll('button')].find((b) => b.textContent!.includes(label))!.click();
      await settle();
    };
    return { page, rows, press, get, settle };
  }

  it('says where a finished batch is: review, decision and load', async () => {
    const stages = ['ready_for_review', 'approved', 'rejected', 'loading', 'load_failed', 'profiling', 'blocked'];
    const { page, rows } = await show([...stages.map((stage, i) => ({ ...summary(`${i}0000000`, 'ready_for_processing', ['valid', null, null]), stage })), summary('70000000', 'loaded', ['valid', null, null])]);
    const words = [/Awaiting review.*Review the result/, /Approved/, /Rejected.*View files/, /Loading.*View files/, /Loading failed.*Try the load again/, /Finished/, /Stopped.*See why it stopped/, /Loaded/];
    words.forEach((word, i) => expect(rows()[i]).toMatch(word));
    expect(page.querySelector('h1')!.textContent).toContain('3 batches need attention');
    expect(page.querySelector('.queue')!.textContent).toMatch(/Review the result.*00000000/s);
  });

  it('says what each batch needs next from the list alone', async () => {
    const { rows, press, get } = await show([
      summary('aaaa1111', 'waiting_for_dependencies', ['invalid', 'valid', null]),
      summary('bbbb2222', 'ready_to_seal', ['valid', 'valid', null]),
      summary('cccc3333', 'ready_for_processing', ['valid', null, null]),
      summary('dddd4444'),
      summary('eeee5555', 'collecting', ['uploading', null, null]),
    ]);
    expect(rows()[0]).toMatch(/aaaa1111.*File rejected.*customers: Rejected.*The header is missing: age\..*policies: Waiting for a file.*Valid, waiting for customers.*claims: Not included.*Replace the rejected customers file/);
    expect(rows()[1]).toMatch(/bbbb2222.*Ready to finish.*customers: Valid.*2\.0 KB.*bbbb2222-customers\.csv.*Review and finish/);
    expect(rows()[2]).toMatch(/customers: Valid.*Finished.*View files/);
    expect(rows()[3]).toMatch(/customers: Not uploaded.*Collecting files.*Upload customers and policies/);
    expect(rows()[4]).toMatch(/customers: Uploading.*Wait for the upload to end/);
    expect(get).not.toHaveBeenCalled();

    await press('Ready to finish');
    expect(rows()).toHaveLength(1);
    expect(rows()[0]).toContain('bbbb2222');
    await press('Needs attention');
    expect(rows()).toHaveLength(1);
    expect(rows()[0]).toContain('aaaa1111');
  });

  it('shows a batch on hold as that, never as something to do', async () => {
    const { page, rows, press } = await show([summary('aaaa1111', 'on_hold', ['invalid', null, null]), summary('bbbb2222')]);
    expect(rows()[0]).toMatch(/On hold.*See why it’s on hold/);
    expect(page.querySelector('h1')!.textContent).toContain('Nothing needs attention');
    await press('On hold');
    expect(rows()).toHaveLength(1);
  });

  it('finds a batch by reference or file name and offers a way back', async () => {
    const { page, rows, press, settle } = await show([summary('aaaa1111', 'ready_for_processing'), summary('bbbb2222', 'ready_for_processing', ['valid', null, null])]);
    const search = page.querySelector<HTMLInputElement>('input[type=search]')!;
    const type = async (text: string) => {
      search.value = text;
      search.dispatchEvent(new Event('input'));
      await settle();
    };
    await type('BBBB');
    expect(rows()).toHaveLength(1);
    await type('2222-Customers');
    expect(rows()).toHaveLength(1);
    await type('zzz');
    expect(page.textContent).toContain('No batches match');
    await press('Show all batches');
    expect(rows()).toHaveLength(2);
  });

  it('forgives how a batch is written, and finds one by its status', async () => {
    const id = '3fa85f64-5717-4562-b3fc-2c963f66afa6';
    const { page, rows, settle } = await show([summary(id, 'ready_for_processing', ['valid', null, null]), summary('bbbb2222', 'on_hold')]);
    const search = page.querySelector<HTMLInputElement>('input[type=search]')!;
    for (const text of ['  3FA85F64 ', 'Batch 3fa85f64', '#3fa85f64', `https://verity.example/batches/${id}?x`, 'customers.CSV', 'on  hold']) {
      search.value = text;
      search.dispatchEvent(new Event('input'));
      await settle();
      expect(rows(), text).toHaveLength(1);
      expect(rows()[0], text).toContain(text.includes('hold') ? 'bbbb2222' : '3fa85f64');
    }
  });

  it('opens narrowed as the address says, and keeps the address in step', async () => {
    const { page, press, settle } = await show([summary('aaaa1111'), summary('bbbb2222', 'on_hold')]);
    const address = vi.spyOn(TestBed.inject(Location), 'replaceState');
    await press('On hold');
    expect(address).toHaveBeenLastCalledWith('/', 'group=held', null);
    page.querySelector('select')!.value = 'oldest';
    page.querySelector('select')!.dispatchEvent(new Event('change'));
    expect(address).toHaveBeenLastCalledWith('/', 'group=held&order=oldest', null);

    const again = TestBed.createComponent(BatchesPage);
    for (const [name, value] of Object.entries({ group: 'held', find: 'bbbb', order: 'oldest' })) again.componentRef.setInput(name, value);
    again.detectChanges();
    await settle();
    again.detectChanges();
    const other = again.nativeElement as HTMLElement;
    expect(other.querySelectorAll('li.row-grid')).toHaveLength(1);
    expect(other.querySelector('.tabs [aria-pressed=true]')!.textContent).toContain('On hold');
    expect([other.querySelector<HTMLInputElement>('input[type=search]')!.value, other.querySelector('select')!.value]).toEqual(['bbbb', 'oldest']);
  });

  it('helps a new user start', async () => {
    const { page } = await show([]);
    expect(page.textContent).toContain('Create your first batch');
    expect(page.querySelector('input[type=search]')).toBeNull();
  });

  it('shows the last list at once, keeps it when a new one can’t be read, and says so', async () => {
    let fail = (_: unknown) => {};
    TestBed.configureTestingModule({ imports: [BatchesPage], providers: [provideRouter([]), { provide: BatchApi, useValue: { kept: [summary('a0000000')], list: () => new Promise((_, no) => (fail = no)) } }] });
    const fixture = TestBed.createComponent(BatchesPage);
    fixture.detectChanges();
    const page = fixture.nativeElement as HTMLElement;
    expect(page.querySelector('li.row-grid')!.textContent).toContain('a0000000');
    expect(page.textContent).toContain('Checking for changes…');
    fail(new Error('down'));
    await new Promise((done) => setTimeout(done, 5));
    fixture.detectChanges();
    expect(page.querySelector('.notice[role=alert]')!.textContent).toContain('This list may be out of date.');
    expect(page.textContent).not.toContain('Checking for changes…');
    expect(page.querySelector('li.row-grid')).not.toBeNull();
  });

  it('keeps a list only for the person it belongs to, and only until something is changed', async () => {
    const session = (id: string) => localStorage.setItem('verity-auth', JSON.stringify({ access_token: 't', expires_at: Date.now() / 1000 + 3600, user: { id } }));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const [api, http] = [TestBed.inject(BatchApi), TestBed.inject(HttpTestingController)];
    const read = async () => {
      const list = api.list(TestBed.inject(DestroyRef));
      http.expectOne('/api/batches').flush([summary('a0000000')]);
      await list;
    };
    session('ana');
    expect(api.kept).toBeUndefined();
    await read();
    expect(api.kept?.length).toBe(1);
    session('ben');
    expect(api.kept).toBeUndefined();
    localStorage.clear(); // signed out
    expect(api.kept).toBeUndefined();
    await read(); // while the session is being renewed, nobody knows whose list it is
    expect(api.kept).toBeUndefined();
    session('ana');
    await read();
    const saved = api.save('b', ['customers']);
    http.expectOne('/api/batches/b').flush({});
    await saved;
    expect(api.kept).toBeUndefined();
    localStorage.clear();
  });
});
