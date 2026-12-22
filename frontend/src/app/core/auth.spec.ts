import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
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
});
