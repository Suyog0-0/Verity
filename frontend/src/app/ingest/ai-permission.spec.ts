import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AiAllowed, AiPermission, AiPermissionPanel } from './ai-permission';

const ask: AiPermission = { notice: 'ask-1', purpose: 'ask', provider: 'cloudflare', model: 'm', text: 'A list of terms is sent.\nYour words stay here.', allowedAt: null, first: true, takenBackAt: null, open: true };
const cleaning: AiPermission = { ...ask, notice: 'cleaning-1', purpose: 'cleaning_plan', text: 'Sentences about your files are sent.', allowedAt: '2026-12-30T10:00:00Z' };

describe('AiPermissionPanel', () => {
  let fixture: ComponentFixture<AiPermissionPanel>, http: HttpTestingController, root: HTMLElement;
  const text = () => root.textContent!.replace(/\s+/g, ' ');
  const button = (name: string) => [...root.querySelectorAll('button')].find((b) => b.textContent!.includes(name));
  const settle = async () => { await new Promise((r) => setTimeout(r)); fixture.detectChanges(); await new Promise((r) => setTimeout(r)); };
  const answer = async (method: string, url: string, list: AiPermission[]) => { http.expectOne({ method, url }).flush(list); await settle(); };

  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [AiPermissionPanel], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(AiPermissionPanel);
    fixture.componentRef.setInput('purpose', 'ask');
    root = fixture.nativeElement;
    document.body.append(root);
    fixture.detectChanges();
  });
  afterEach(() => { fixture.destroy(); http.verify(); });

  it('shows what is sent before it can be allowed, and never takes a yes to another use for this one', async () => {
    await answer('GET', '/api/ai/permissions', [ask, cleaning]);
    expect(text()).toContain('A list of terms is sent.');
    expect(text()).not.toContain('Sentences about your files');
    expect(fixture.componentInstance.allowed()).toBe(false);
    expect(button('Take this back')).toBeUndefined();
    expect(text()).toContain('Model: m, at cloudflare');
  });

  it('allows it and takes it back, says so, and keeps the keyboard in place', async () => {
    await answer('GET', '/api/ai/permissions', [ask]);
    button('Allow this')!.focus();
    button('Allow this')!.click();
    await answer('PUT', '/api/ai/permissions/ask-1', [{ ...ask, allowedAt: '2026-12-30T10:00:00Z' }]);
    expect(fixture.componentInstance.allowed()).toBe(true);
    expect(text()).toContain('Nothing has been sent yet.');
    expect(document.activeElement!.tagName).toBe('SUMMARY');
    button('Take this back')!.click();
    await answer('DELETE', '/api/ai/permissions/ask', [{ ...ask, takenBackAt: '2026-12-30T11:00:00Z' }]);
    expect(document.activeElement!.textContent).toContain('You took this back on');
    expect(button('Allow this')).toBeDefined();
    expect(fixture.componentInstance.allowed()).toBe(false);
    expect(text()).toContain('Nothing more is sent.');
  });

  it('isn’t open with a yes to the second model only, which can still be taken back', async () => {
    await answer('GET', '/api/ai/permissions', [ask, { ...ask, notice: 'ask-2', model: 'm2', allowedAt: '2026-12-30T10:00:00Z', first: false }]);
    expect(fixture.componentInstance.allowed()).toBe(false);
    expect(button('Allow this')).toBeDefined();
    expect(button('Take this back')).toBeDefined();
  });

  it('stays closed without a text', async () => {
    await answer('GET', '/api/ai/permissions', []);
    expect(text()).toContain('This can’t be used yet');
    expect(button('Allow')).toBeUndefined();
  });

  it('says why a yes was refused, and doesn’t count it', async () => {
    await answer('GET', '/api/ai/permissions', [ask]);
    button('Allow this')!.click();
    http.expectOne('/api/ai/permissions/ask-1').flush({ detail: 'This text has changed.', code: 'notice_ended' }, { status: 409, statusText: 'Conflict' });
    await settle();
    expect(text()).toContain('This text has changed.');
    expect(fixture.componentInstance.allowed()).toBe(false);
  });
});

describe('AiAllowed', () => {
  const show = async (list: AiPermission[] | null) => {
    TestBed.configureTestingModule({ imports: [AiAllowed], providers: [provideHttpClient(), provideHttpClientTesting()] });
    const fixture = TestBed.createComponent(AiAllowed), http = TestBed.inject(HttpTestingController);
    const settle = async () => { await new Promise((r) => setTimeout(r)); fixture.detectChanges(); };
    fixture.detectChanges();
    http.expectOne('/api/ai/permissions').flush(list, list ? {} : { status: 500, statusText: 'No' });
    await settle();
    return { root: fixture.nativeElement as HTMLElement, http, settle };
  };

  it('lists only what was allowed, so it can be taken back at any time', async () => {
    const { root, http, settle } = await show([ask, cleaning]);
    http.expectOne('/api/ai/permissions').flush([ask, cleaning]);
    await settle();
    expect([...root.querySelectorAll('h3')].map((h) => h.textContent)).toEqual(['Suggestions for cleaning']);
    [...root.querySelectorAll('button')].find((b) => b.textContent!.includes('Take this back'))!.click();
    http.expectOne({ method: 'DELETE', url: '/api/ai/permissions/cleaning_plan' }).flush([ask]);
    await settle();
    expect(root.textContent).toContain('Nothing more is sent.');
  });

  it('still says what was taken back, and offers no yes while AI is off', async () => {
    const back = { ...cleaning, allowedAt: null, takenBackAt: '2026-12-30T11:00:00Z', open: false };
    const { root, http, settle } = await show([ask, back]);
    http.expectOne('/api/ai/permissions').flush([ask, back]);
    await settle();
    expect(root.textContent).toContain('You took this back on');
    expect(root.querySelector('button')).toBeNull();
  });

  it('shows nothing without a yes, and says when it couldn’t look', async () => {
    expect((await show([ask])).root.textContent!.trim()).toBe('');
    TestBed.resetTestingModule();
    expect((await show(null)).root.textContent).toContain('couldn’t be read');
  });
});
