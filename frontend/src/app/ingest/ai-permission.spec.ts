import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AiPermission, AiPermissionPanel } from './ai-permission';

const ask: AiPermission = { notice: 'ask-1', purpose: 'ask', provider: 'cloudflare', model: 'm', text: 'A list of terms is sent.\nYour words stay here.', allowedAt: null };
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
    await answer('DELETE', '/api/ai/permissions/ask', [ask]);
    expect(fixture.componentInstance.allowed()).toBe(false);
    expect(text()).toContain('Nothing more is sent.');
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
