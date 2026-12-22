import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { vi } from 'vitest';
import { Auth, authInterceptor } from './auth';

describe('authInterceptor', () => {
  it('sends the token to the Verity API and never to storage', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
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
