import { HttpErrorResponse, HttpEventType, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { messageFrom, Batch, Dataset, DatasetState, Upload } from './batch-api';
import { BatchPage } from './batch-page';

const ID = '0199aaaa-0000-7000-8000-000000000000';
const upload = (dataset: Dataset, status: Upload['status'], rejectReason: string | null = null): Upload => ({
  id: `${dataset}-${status}`, dataset, revision: 1, fileName: `${dataset}.csv`, sizeBytes: 2048, sha256: 'ab'.repeat(32), status, rejectReason, createdAt: '2026-12-22T10:00:00Z',
});
const dataset = (name: Dataset, change: Partial<DatasetState> = {}): DatasetState => ({ dataset: name, expected: true, state: 'missing', waitingFor: [], current: null, ...change });
const valid = (name: Dataset, waitingFor: Dataset[] = []) => dataset(name, { state: 'valid', waitingFor, current: upload(name, 'valid') });
const batch = (change: Partial<Batch> = {}): Batch => ({
  id: ID, status: 'collecting', revision: 1, createdAt: '2026-12-22T10:00:00Z', sealedAt: null, uploads: [],
  datasets: [dataset('customers'), dataset('policies', { waitingFor: ['customers'] }), dataset('claims', { waitingFor: ['policies'] })], ...change,
});

describe('BatchPage', () => {
  let fixture: ComponentFixture<BatchPage>;
  let http: HttpTestingController;
  const page = () => fixture.nativeElement as HTMLElement;
  const words = (b: Element) => [...b.querySelectorAll('app-doing > :not(.invisible)')].map((l) => l.textContent).join('') || b.textContent!; // a button at work shows other words
  const button = (label: string) => [...page().querySelectorAll('button')].find((b) => words(b).trim() === label);
  const settle = async () => {
    await new Promise((done) => setTimeout(done, 5));
    await fixture.whenStable();
  };

  // jsdom has no modal dialogs.
  beforeAll(() => {
    HTMLDialogElement.prototype.showModal ??= function () { this.open = true; };
    HTMLDialogElement.prototype.close ??= function () { this.open = false; };
  });

  /** The request goes out once the file is fingerprinted, which takes longer on a busy machine. */
  const uploadRequest = () => vi.waitFor(() => http.expectOne(`/api/batches/${ID}/uploads`));

  async function show(first: Batch) {
    await TestBed.configureTestingModule({ imports: [BatchPage], providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()] }).compileComponents();
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(BatchPage);
    fixture.componentRef.setInput('id', ID);
    fixture.detectChanges();
    http.expectOne(`/api/batches/${ID}`).flush(first);
    await settle();
  }

  function choose(index: number, file: File) {
    const picker = page().querySelectorAll<HTMLInputElement>('input[type=file]')[index];
    Object.defineProperty(picker, 'files', { value: [file], configurable: true });
    picker.dispatchEvent(new Event('change'));
  }

  const dialog = () => page().querySelector('dialog[open]');

  it('says why a batch is on hold and offers no way to change or finish it', async () => {
    const refused = dataset('policies', { state: 'invalid' }); // a hold matters more than what a file still needs
    await show(batch({ status: 'on_hold', heldReason: 'Kept as test evidence.', datasets: [valid('customers'), refused, dataset('claims', { expected: false })], uploads: [upload('customers', 'valid')] }));
    expect(page().querySelector('h1')!.textContent).toBe('On hold');
    expect(page().querySelector('#finish-why')!.textContent).toMatch(/Kept as test evidence\..*Only an administrator can remove the hold/s);
    for (const label of ['Finish batch', 'Revise batch', 'Leave out', 'Include', 'Replace file']) expect(button(label)).toBeUndefined();
    expect(page().querySelector('input[type=file]')).toBeNull();
    expect(page().textContent).toContain('customers.csv');
  });

  it('keeps showing a loaded batch, but offers no way to change it', async () => {
    const files = [valid('customers'), dataset('policies', { expected: false }), dataset('claims', { expected: false })];
    await show(batch({ status: 'loaded', sealedAt: '2026-12-22T11:00:00Z', datasets: files }));
    expect(page().textContent).toContain('this batch is complete and can’t be changed');
    expect(button('Revise batch')).toBeUndefined();
    http.expectOne(`/api/batches/${ID}/preparation`);
  });

  it('takes its title from the preparation, because the batch itself doesn’t say how far it is', async () => {
    await show(batch({ status: 'ready_for_processing', sealedAt: '2026-12-22T11:00:00Z', datasets: [valid('customers'), valid('policies'), valid('claims')] }));
    const title = () => page().querySelector('h1')!.textContent;
    expect(title()).toBe('Files are locked');
    const preparation = http.expectOne(`/api/batches/${ID}/preparation`);
    preparation.flush({ status: 'blocked', attempt: 1, outcomeMessage: 'A check failed.', finishedAt: null, steps: [], report: null, rules: null, planVersion: null });
    await settle();
    expect(title()).toBe('Stopped');
    expect(page().querySelector('#finish-why')!.textContent).toContain('A check failed.');
  });

  it('says at once how far a batch is, when the batch says so itself', async () => {
    await show(batch({ status: 'ready_for_processing', stage: 'ready_for_review', sealedAt: '2026-12-22T11:00:00Z', datasets: [valid('customers'), valid('policies'), valid('claims')] }));
    expect(page().querySelector('h1')!.textContent).toBe('Review the result');
    expect(page().querySelector('.is-you')).not.toBeNull();
    expect(page().querySelector('#finish-why .skeleton')).not.toBeNull(); // what came of it is still on its way
    http.expectOne(`/api/batches/${ID}/preparation`).flush(null, { status: 503, statusText: 'x' });
    await settle();
    expect(page().querySelector('#finish-why .skeleton')).toBeNull(); // nothing is on its way any more
  });

  it('stops asking when the page is left', async () => {
    await show(batch({ status: 'ready_for_processing', sealedAt: '2026-12-22T11:00:00Z', datasets: [valid('customers'), valid('policies'), valid('claims')] }));
    const preparation = http.expectOne(`/api/batches/${ID}/preparation`);
    fixture.destroy();
    expect(preparation.cancelled).toBe(true);
  });

  it('names missing files and keeps Finish batch disabled', async () => {
    await show(batch({ status: 'waiting_for_dependencies', datasets: [dataset('customers'), valid('policies', ['customers']), dataset('claims', { expected: false })] }));
    expect(page().querySelector('h1')!.textContent).toBe('Upload customers');
    expect(page().textContent).toContain('This file is valid and stored. It’s waiting for customers.');
    expect(button('Finish batch')!.disabled).toBe(true);
  });

  it('opens the file box of the file the title asks for', async () => {
    await show(batch({ datasets: [valid('customers'), dataset('policies'), dataset('claims')] }));
    const opened: string[] = [];
    page().querySelectorAll<HTMLInputElement>('input[type=file]').forEach((box) => box.addEventListener('click', (e) => { e.preventDefault(); opened.push(box.id); }));
    button('Choose the policies file')!.click();
    expect(opened).toEqual(['file-policies']);
  });

  it('says when a file that was left out is needed after all', async () => {
    await show(batch({ status: 'waiting_for_dependencies', datasets: [dataset('customers', { expected: false }), valid('policies', ['customers']), dataset('claims', { expected: false })] }));
    const rows = [...page().querySelectorAll('app-dataset-row')].map((r) => r.textContent);
    expect(rows[0]).toContain('Another file in this batch needs this one.');
    expect(rows[2]).toContain('This batch can be finished without a claims file.');
    expect(page().querySelector('h1')!.textContent).toBe('Add customers to this batch');
  });

  it('shows a file as left out at once, and puts it back with the reason when the server refuses', async () => {
    await show(batch({ datasets: [valid('customers'), dataset('policies'), dataset('claims')] }));
    const claims = () => page().querySelectorAll('app-dataset-row')[2].textContent!;
    const press = async () => { [...page().querySelectorAll<HTMLButtonElement>('app-dataset-row button')].find((b) => /Leave out.*claims/.test(b.textContent!))!.click(); fixture.detectChanges(); };
    await press();
    expect(claims()).toContain('Add');
    expect(page().querySelector('h1')!.textContent).toContain('claims'); // what it means for the batch is for the server to say
    expect(button('Finish batch')!.disabled).toBe(true);
    http.expectOne({ url: `/api/batches/${ID}`, method: 'PUT' }).flush({ detail: 'Verity is busy.' }, { status: 503, statusText: 'x' });
    await settle();
    expect(claims()).toMatch(/Leave out.*This didn’t change\. Verity is busy\./s);
    expect(page().querySelector('.band .notice')).toBeNull();

    await press();
    http.expectOne({ url: `/api/batches/${ID}`, method: 'PUT' }).flush(batch({ datasets: [valid('customers'), dataset('policies'), dataset('claims', { expected: false })] }));
    await settle();
    expect(claims()).not.toContain('This didn’t change');
    expect(page().querySelector('h1')!.textContent).toBe('Upload policies');
  });

  it('asks before sealing, locks the files, then asks before revising', async () => {
    const files = [valid('customers'), valid('policies'), valid('claims')];
    await show(batch({ status: 'ready_to_seal', datasets: files }));
    button('Finish batch')!.click();
    http.expectNone(`/api/batches/${ID}/seal`);
    expect(dialog()!.textContent).toContain('claims.csv');
    button('Finish and lock files')!.click();
    const seal = http.expectOne(`/api/batches/${ID}/seal`);
    expect(seal.request.body).toEqual({ revision: 1 });
    await settle();
    expect(button('Locking files…')!.disabled).toBe(true);
    seal.flush(batch({ status: 'ready_for_processing', sealedAt: '2026-12-22T11:00:00Z', datasets: files }));
    await settle();
    expect(page().textContent).toContain('Files are locked');
    expect(page().querySelector('input[type=file]')).toBeNull();
    expect(button('Finish batch')).toBeUndefined();
    button('Revise batch')!.click();
    http.expectNone(`/api/batches/${ID}/revise`);
    button('Start revision 2')!.click();
    expect(http.expectOne(`/api/batches/${ID}/revise`).request.body).toEqual({ revision: 1 });
  });

  it('shows real progress, uploads straight to storage, and reports a rejection', async () => {
    await show(batch());
    choose(0, new File(['customer_id\nC1\n'], 'customers.csv', { type: 'text/csv' }));
    const request = await uploadRequest();
    expect(request.request.body).toMatchObject({ dataset: 'customers', fileName: 'customers.csv', sizeBytes: 15 });
    expect(request.request.body.sha256).toMatch(/^[0-9a-f]{64}$/);
    request.flush({ uploadId: 'u1', uploadUrl: 'https://storage.test/signed', contentType: 'text/csv' });
    await settle();
    const put = http.expectOne('https://storage.test/signed');
    put.event({ type: HttpEventType.UploadProgress, loaded: 6, total: 15 });
    await settle();
    expect(page().querySelector('progress')!.value).toBe(40);
    put.flush('');
    await settle();
    expect(page().textContent).toContain('Validating');
    const bad = upload('customers', 'invalid', 'The header is missing: age.');
    http.expectOne(`/api/batches/${ID}/uploads/u1/complete`).flush(batch({ datasets: [dataset('customers', { state: 'invalid' }), dataset('policies'), dataset('claims')], uploads: [bad] }));
    await settle();
    expect(page().textContent).toMatch(/customers\.csv was rejected\.\s*The header is missing: age\./);
    expect(page().querySelector('progress')).toBeNull();
  });

  it('forgets a rejection from an earlier revision', async () => {
    const files = [dataset('customers'), dataset('policies', { expected: false }), dataset('claims', { expected: false })];
    await show(batch({ revision: 2, datasets: files, uploads: [upload('customers', 'invalid', 'The header is missing: age.')] }));
    expect(page().querySelector('app-dataset-row')!.textContent).not.toContain('was rejected');
    expect(page().querySelector('[aria-labelledby=history]')!.textContent).toContain('The header is missing: age.');
  });

  it('takes one dropped file, and only while files can change', async () => {
    const drop = (files: File[]) => page().querySelector('app-dataset-row')!.dispatchEvent(Object.assign(new Event('drop'), { dataTransfer: { files } }));
    await show(batch());
    drop([new File(['x'], 'a.csv'), new File(['x'], 'b.csv')]);
    await settle();
    expect(page().textContent).toContain('Drop one file at a time.');
    drop([new File(['x'], 'customers.csv')]);
    expect((await uploadRequest()).request.body).toMatchObject({ dataset: 'customers', fileName: 'customers.csv' });

    TestBed.resetTestingModule();
    await show(batch({ sealedAt: '2026-12-22T11:00:00Z', datasets: [valid('customers'), valid('policies'), valid('claims')] }));
    drop([new File(['x'], 'customers.csv')]);
    await settle();
    http.expectNone(`/api/batches/${ID}/uploads`);
  });

  it('carries on to the check when storage already has the file', async () => {
    await show(batch());
    choose(0, new File(['x'], 'customers.csv'));
    (await uploadRequest()).flush({ uploadId: 'u1', uploadUrl: 'https://storage.test/signed', contentType: 'text/csv' });
    await settle();
    const put = http.expectOne('https://storage.test/signed');
    expect(put.request.headers.get('If-None-Match')).toBe('*');
    put.flush('', { status: 412, statusText: 'Precondition Failed' });
    await settle();
    http.expectOne(`/api/batches/${ID}/uploads/u1/complete`).flush(batch({ datasets: [valid('customers'), dataset('policies'), dataset('claims')] }));
    await settle();
    expect(page().textContent).toContain('Replace file');
  });

  it('says so when the chosen file is the one already accepted', async () => {
    const same = batch({ datasets: [valid('customers'), dataset('policies'), dataset('claims')] });
    await show(same);
    choose(0, new File(['x'], 'copy.csv'));
    (await uploadRequest()).flush({ uploadId: 'u1', uploadUrl: null, contentType: 'text/csv' });
    await settle();
    http.expectOne(`/api/batches/${ID}/uploads/u1/complete`).flush(same);
    await settle();
    expect(page().textContent).toContain('copy.csv has the same contents as the file already here, so nothing changed.');
  });

  it('asks before the page closes only while a file is uploading', async () => {
    const leave = () => !window.dispatchEvent(new Event('beforeunload', { cancelable: true }));
    await show(batch());
    expect(leave()).toBe(false);
    choose(0, new File(['x'], 'customers.csv'));
    await uploadRequest();
    expect(leave()).toBe(true);
  });

  it('refuses a file of another kind without calling the API, and shows the API’s own refusals', async () => {
    await show(batch({ status: 'ready_to_seal', datasets: [valid('customers'), dataset('policies', { expected: false }), dataset('claims', { expected: false })] }));
    choose(0, new File(['x'], 'customers.xlsx'));
    await settle();
    expect(page().textContent).toContain('Verity can’t read customers.xlsx. Choose a file whose name ends in .csv, .tsv, .txt, .json or .jsonl.');
    http.expectNone(`/api/batches/${ID}/uploads`);

    button('Finish batch')!.click();
    button('Finish and lock files')!.click();
    http.expectOne(`/api/batches/${ID}/seal`).flush({ detail: 'This batch is now at revision 2. Refresh and try again.' }, { status: 409, statusText: 'Conflict' });
    await settle();
    expect(page().textContent).toContain('This batch is now at revision 2.');
  });

  it('says that a mistyped address leads nowhere, not that Verity is down', () => {
    expect(messageFrom(new HttpErrorResponse({ status: 404, url: '/api/batches/not-an-id', error: { title: 'Not Found' } }))).toContain('doesn’t lead to anything');
    expect(messageFrom(new HttpErrorResponse({ status: 0, url: '/api/batches/not-an-id' }))).toContain('isn’t responding');
  });
});
