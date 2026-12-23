import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { Auth } from '../core/auth';
import { SignIn } from './sign-in';

describe('SignIn', () => {
  it('explains empty fields without calling the server, then shows a refused sign-in', async () => {
    const prepare = vi.fn();
    const signIn = vi.fn(async () => 'That email and password don’t match an account.');
    TestBed.configureTestingModule({ imports: [SignIn], providers: [provideRouter([]), { provide: Auth, useValue: { signIn, prepare } }] });
    const fixture = TestBed.createComponent(SignIn);
    await fixture.whenStable();
    const page = fixture.nativeElement as HTMLElement;
    const submit = async () => {
      page.querySelector('form')!.dispatchEvent(new Event('submit'));
      await fixture.whenStable();
    };
    expect(prepare).toHaveBeenCalledOnce(); // before the button is pressed
    const type = (id: string, value: string) => {
      const box = page.querySelector<HTMLInputElement>(id)!;
      box.value = value;
      box.dispatchEvent(new Event('input'));
    };

    await submit();
    expect(page.textContent).toContain('Enter your email address.');
    expect(page.textContent).toContain('Enter your password.');
    expect(signIn).not.toHaveBeenCalled();

    type('#email', ' ana@example.com ');
    type('#password', ' secret ');
    await submit();
    expect(signIn).toHaveBeenCalledWith('ana@example.com', ' secret ');
    expect(page.querySelector('[role=alert]')!.textContent).toContain('don’t match an account');
  });
});
