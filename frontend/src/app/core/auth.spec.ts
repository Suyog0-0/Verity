import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { vi } from 'vitest';
import { apiOrigin, Auth, authInterceptor, signedIn, signedOut } from './auth';

describe('authInterceptor', () => {
  it('sends the token to the Verity API and never to storage', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor, apiOrigin])),
        provideHttpClientTesting(),
        { provide: Auth, useValue: { token: () => Promise.resolve('user-token') } },
      ],
    });
    const http = TestBed.inject(HttpClient);
    const backend = TestBed.inject(HttpTestingController);
    http.get('/api/batches').subscribe();
    http.put('https://storage.test/signed', 'file').subscribe();
    http.put('https://evil.test/api/batches', 'file').subscribe();
    await new Promise((done) => setTimeout(done));

    expect(backend.expectOne('/api/batches').request.headers.get('Authorization')).toBe('Bearer user-token');
    expect(backend.expectOne('https://storage.test/signed').request.headers.has('Authorization')).toBe(false);
    expect(backend.expectOne('https://evil.test/api/batches').request.headers.has('Authorization')).toBe(false);
  });

  it('returns to sign-in when the API refuses the token, but not when storage refuses a file', async () => {
    const signOut = vi.fn(async () => undefined);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: Auth, useValue: { token: async () => 'old-token', signOut } },
      ],
    });
    const go = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    const http = TestBed.inject(HttpClient);
    const backend = TestBed.inject(HttpTestingController);
    const refuse = async (url: string) => {
      http.get(url).subscribe({ error: () => undefined });
      await new Promise((done) => setTimeout(done));
      backend.expectOne(url).flush('', { status: 401, statusText: 'Unauthorized' });
      await new Promise((done) => setTimeout(done));
    };

    await refuse('https://storage.test/signed');
    expect(signOut).not.toHaveBeenCalled();
    await refuse('/api/batches');
    expect(signOut).toHaveBeenCalledOnce();
    expect(go).toHaveBeenCalledWith('/sign-in?ended');
  });
});

@Component({ template: 'page' })
class Page {}

describe('signed-in and signed-out pages', () => {
  afterEach(() => localStorage.clear());

  /** Opens a page and returns where the visitor ends up. */
  async function open(url: string, token: () => Promise<string | undefined>, stored = true) {
    if (stored) localStorage.setItem('verity-auth', '{}');
    const asked = vi.fn(token);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'sign-in', component: Page, canActivate: [signedOut] }, { path: '', component: Page, canActivate: [signedIn] }]),
        { provide: Auth, useValue: { token: asked } },
      ],
    });
    await (await RouterTestingHarness.create()).navigateByUrl(url);
    return { url: TestBed.inject(Router).url, asked, stored: localStorage.getItem('verity-auth') };
  }

  it('sends someone who is signed in from the sign-in page to their batches, and keeps their session', async () => {
    const { url, stored } = await open('/sign-in', async () => 'token');
    expect(url).toBe('/');
    expect(stored).toBe('{}');
  });

  it('shows the sign-in page to a new visitor without asking about a session', async () => {
    const { url, asked } = await open('/sign-in', async () => undefined, false);
    expect(url).toBe('/sign-in');
    expect(asked).not.toHaveBeenCalled();
  });

  it('explains an expired session once, without going back and forth', async () => {
    const { url, asked } = await open('/', async () => undefined);
    expect(url).toMatch(/^\/sign-in\?ended/);
    expect(asked).toHaveBeenCalledTimes(2); // once by each page
  });

  it('sends someone without a session to sign in, without asking the server', async () => {
    const { url, asked } = await open('/', async () => undefined, false);
    expect(url).toBe('/sign-in');
    expect(asked).not.toHaveBeenCalled();
  });

  it('opens the page when the session can’t be checked, so the page can say what’s wrong', async () => {
    expect((await open('/', () => Promise.reject(new Error('down')))).url).toBe('/');
  });
});

describe('an API that never answers', () => {
  it('counts as not responding after 90 seconds', async () => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const failed = vi.fn();
    TestBed.inject(Auth).token().catch(failed);
    await vi.advanceTimersByTimeAsync(89_000);
    expect(failed).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(2_000);
    expect(failed).toHaveBeenCalledWith(expect.objectContaining({ status: 0 }));
    vi.useRealTimers();
  });
});
