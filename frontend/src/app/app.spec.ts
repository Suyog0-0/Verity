import { Component, Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { App } from './app';
import { Auth } from './core/auth';

@Component({ template: 'page' })
class Page {}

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
    await go('/activity/batches/3fa85f64-5717');
    expect(current()).toBe('3fa85f64');
    expect(fixture.nativeElement.querySelector('nav [aria-current=true]').textContent).toBe('Activity');
    await go('/ask');
    expect(current()).toBe('Ask');
    expect(await go('/sign-in')).toBeUndefined();
  });

  /** Opens one page with the loading screen of index.html in place. */
  async function start(page: () => Promise<Type<unknown>>) {
    document.body.insertAdjacentHTML('beforeend', '<div id="boot"><form></form></div>');
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: '', loadComponent: page }]), { provide: Auth, useValue: { email: async () => undefined } }] });
    const fixture = TestBed.createComponent(App);
    await TestBed.inject(Router).navigateByUrl('/').catch(() => undefined);
    await fixture.whenStable();
    return document.getElementById('boot');
  }
  afterEach(() => document.getElementById('boot')?.remove());

  it('takes the loading screen away once a page is there', async () => {
    expect(await start(async () => Page)).toBeNull();
  });

  it('says so on the loading screen when the first page can’t load', async () => {
    const boot = await start(() => Promise.reject(new Error('offline')));
    expect(boot?.hasAttribute('data-failed')).toBe(true);
    expect(boot?.querySelector('form')?.getAttribute('action')).toBe('/'); // tries the page that was asked for
  });
});
