import { Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Auth } from '../core/auth';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { Brand } from '../ui/brand';
import { Tally } from '../ui/tally';

@Component({
  imports: [Doing, Icon, Brand, Tally],
  templateUrl: './sign-in.html',
})
export class SignIn {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  private readonly emailBox = viewChild.required<ElementRef<HTMLInputElement>>('emailBox');
  private readonly passwordBox = viewChild.required<ElementRef<HTMLInputElement>>('passwordBox');
  protected readonly visible = signal(false);
  protected readonly busy = signal(false);
  /** The message is about a session that ended, which isn't the user's mistake. */
  protected readonly ended = signal(inject(ActivatedRoute).snapshot.queryParamMap.has('ended'));
  protected readonly error = signal(this.ended() ? 'Your session has ended. Sign in again.' : '');
  protected readonly emailError = signal('');
  protected readonly passwordError = signal('');

  constructor() {
    this.auth.prepare();
  }

  private readonly odd = (email: string) => (/^\S+@\S+$/.test(email) ? '' : 'Enter a full email address, like name@company.com.');
  /** Something half-typed is worth a word. An empty box may just not be filled in yet. */
  protected leftEmail() {
    const email = this.emailBox().nativeElement.value.trim();
    if (email) this.emailError.set(this.odd(email));
  }

  protected async submit() {
    if (this.busy()) return;
    const email = this.emailBox().nativeElement.value.trim();
    const password = this.passwordBox().nativeElement.value;
    this.error.set('');
    this.ended.set(false);
    this.emailError.set(email ? this.odd(email) : 'Enter your email address.');
    this.passwordError.set(password ? '' : 'Enter your password.');
    if (this.emailError()) return this.emailBox().nativeElement.focus();
    if (this.passwordError()) return this.passwordBox().nativeElement.focus();

    this.busy.set(true);
    const problem = await this.auth.signIn(email, password);
    if (problem) this.error.set(problem);
    else await this.router.navigateByUrl('/');
    this.busy.set(false);
  }
}
