import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Batch, BatchApi, BatchSummary, Dataset } from './batch-api';
import { BatchesPage } from './batches-page';

const summary = (id: string, status: BatchSummary['status'] = 'collecting', expectedDatasets: Dataset[] = ['customers', 'policies']): BatchSummary =>
  ({ id, status, revision: 1, expectedDatasets, createdAt: '2026-12-22T10:00:00Z' });
const detail = (id: string, status: Batch['status'], customers: 'missing' | 'invalid' | 'valid'): Batch => ({
  id, status, revision: 1, createdAt: '2026-12-22T10:00:00Z', sealedAt: null, uploads: [],
  datasets: [
    { dataset: 'customers', expected: true, state: customers, waitingFor: [], current: null },
    { dataset: 'policies', expected: true, state: 'valid', waitingFor: customers === 'valid' ? [] : ['customers'], current: null },
    { dataset: 'claims', expected: false, state: 'missing', waitingFor: [], current: null },
  ],
});

describe('BatchesPage', () => {
  async function show(list: BatchSummary[], details: Record<string, Batch> = {}) {
    const read: string[] = [];
    const get = async (id: string) => (read.push(id), details[id] ?? Promise.reject(new Error('down')));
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
    return { page, rows, press, read, settle };
  }

  it('says what each batch needs next, without reading finished ones', async () => {
    const { rows, press, read } = await show(
      [summary('aaaa1111'), summary('bbbb2222'), summary('cccc3333', 'ready_for_processing'), summary('dddd4444')],
      { aaaa1111: detail('aaaa1111', 'waiting_for_dependencies', 'invalid'), bbbb2222: detail('bbbb2222', 'ready_to_seal', 'valid') },
    );
    expect(read).toEqual(['aaaa1111', 'bbbb2222', 'dddd4444']);
    expect(rows()[0]).toMatch(/customers: Invalid.*policies: Waiting for dependencies.*Replace the rejected customers file/);
    expect(rows()[1]).toMatch(/Ready to finish.*Review and finish/);
    expect(rows()[2]).toMatch(/customers: Valid.*Finished.*Nothing to do/);
    expect(rows()[3]).toContain('Open to see its files'); // its details couldn't be read

    await press('Ready to finish');
    expect(rows()).toHaveLength(1);
    expect(rows()[0]).toContain('bbbb2222');
  });

  it('finds a batch by reference and offers a way back', async () => {
    const { page, rows, press, settle } = await show([summary('aaaa1111', 'ready_for_processing'), summary('bbbb2222', 'ready_for_processing')]);
    const search = page.querySelector<HTMLInputElement>('input[type=search]')!;
    const type = async (text: string) => {
      search.value = text;
      search.dispatchEvent(new Event('input'));
      await settle();
    };
    await type('BBBB');
    expect(rows()).toHaveLength(1);
    await type('zzz');
    expect(page.textContent).toContain('No batches match');
    await press('Show all batches');
    expect(rows()).toHaveLength(2);
  });

  it('doesn’t claim nothing matches while batches are still being read', async () => {
    let finish!: (batch: Batch) => void;
    const { page, press, settle } = await show([summary('aaaa1111')], { aaaa1111: new Promise<Batch>((done) => (finish = done)) as unknown as Batch });
    await press('Needs files');
    expect(page.textContent).toContain('Still reading your batches');
    expect(page.textContent).not.toContain('No batches match');
    finish(detail('aaaa1111', 'ready_to_seal', 'valid'));
    await settle();
    expect(page.textContent).toContain('No batches match');
  });

  it('helps a new user start', async () => {
    const { page } = await show([]);
    expect(page.textContent).toContain('Create your first batch');
    expect(page.querySelector('input[type=search]')).toBeNull();
  });
});
