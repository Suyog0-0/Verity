import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Explanations } from './explanations';
import { ExplanationView } from './plan-api';

const URL = '/api/batches/b1/explanations';
const VIEW: ExplanationView = { facts: [
  { id: 'f1', kind: 'set_aside', says: '31 rows in customers (age) were set aside: a required value is missing.', help: 'Only the original record can say it.', need: 'record' },
  { id: 'f2', kind: 'set_aside', says: '12 rows in customers (region) were set aside: a value has no known meaning.', help: 'Your answer decides how it’s read.', need: 'answer' },
  { id: 'f3', kind: 'rewritten', says: '40 values were rewritten.', help: 'Nothing to do.', need: 'nothing' }] };

describe('Explanations', () => {
  let fixture: ComponentFixture<Explanations>;
  let http: HttpTestingController;
  const root = () => fixture.nativeElement as HTMLElement;
  const text = () => root().textContent!.replace(/\s+/g, ' ');
  const settle = async () => { await new Promise((r) => setTimeout(r)); fixture.detectChanges(); };
  const start = async (view: Partial<ExplanationView> | null) => {
    fixture = TestBed.createComponent(Explanations);
    fixture.componentRef.setInput('batch', 'b1');
    fixture.componentRef.setInput('result', 'h1');
    fixture.detectChanges();
    const asked = http.expectOne({ method: 'GET', url: URL });
    if (view) asked.flush({ ...VIEW, ...view }); else asked.flush({}, { status: 404, statusText: 'Not Found' });
    await settle();
  };
  beforeEach(() => { TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] }); http = TestBed.inject(HttpTestingController); });
  afterEach(() => http.verify());

  it('explains without AI, with what a person can do about it first, and doesn’t mention AI', async () => {
    await start({});
    expect([...root().querySelectorAll('h4')].map((h) => h.textContent)).toEqual(['Your answer may help', 'Only the original record can tell']);
    expect(root().querySelector('details')!.open).toBe(false);
    expect(root().querySelector('details')!.textContent).toContain('40 values were rewritten.');
    expect(text()).toContain('31 rows in customers (age) were set aside: a required value is missing.');
    expect(text()).toContain('Verity can’t know why a value is missing or wrong');
    expect(text()).not.toMatch(/\bAI\b/);
    expect(root().querySelector('button')).toBeNull();
  });

  it('shows nothing when there is nothing to explain, or when the API is older than the website', async () => {
    await start({ facts: [] });
    expect(text().trim()).toBe('');
    await start(null);
    expect(text().trim()).toBe('');
  });

  it('explains a new result anew', async () => {
    await start({});
    fixture.componentRef.setInput('result', 'h2');
    fixture.detectChanges();
    http.expectOne({ method: 'GET', url: URL }).flush({ ...VIEW, facts: [VIEW.facts[2]] });
    await settle();
    expect(text()).not.toContain('31 rows');
  });
});
