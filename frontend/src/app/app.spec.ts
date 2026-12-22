import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { App } from './app';
import { Auth } from './core/auth';

describe('App', () => {
  it('shows who is signed in, and no header on the sign-in page', async () => {
    await TestBed.configureTestingModule({ imports: [App], providers: [provideRouter([{ path: '**', children: [] }]), { provide: Auth, useValue: { email: async () => 'ana@example.com' } }] }).compileComponents();
    const fixture = TestBed.createComponent(App);
    const go = async (url: string) => {
      await TestBed.inject(Router).navigateByUrl(url);
      await fixture.whenStable();
      return fixture.nativeElement.querySelector('header')?.textContent;
    };
    expect(await go('/')).toContain('ana@example.com');
    const current = () => fixture.nativeElement.querySelector('nav [aria-current=page]')?.textContent;
    expect(current()).toBe('Batches');
    expect(await go('/batches/3fa85f64-5717')).toContain('3fa85f64');
    expect(current()).toBe('3fa85f64');
    await go('/ask');
    expect(current()).toBe('Ask');
    expect(await go('/sign-in')).toBeUndefined();
  });
});
