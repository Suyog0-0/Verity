import { Component, ElementRef, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Auth } from '../core/auth';
import { Icon } from '../ui/icon';
import { Brand } from '../ui/brand';
import { DATASET_INFO, DATASETS } from './batch-api';

@Component({
  imports: [FormsModule, Icon, Brand],
  templateUrl: './sign-in.html',
})
export class SignIn {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  private readonly emailBox = viewChild.required<ElementRef<HTMLInputElement>>('emailBox');
  private readonly passwordBox = viewChild.required<ElementRef<HTMLInputElement>>('passwordBox');
  protected readonly names = DATASETS;
  protected readonly info = DATASET_INFO;
  protected email = '';
  protected password = '';
  protected readonly visible = signal(false);
  protected readonly busy = signal(false);
  /** The message is about a session that ended, which isn't the user's mistake. */
  protected readonly ended = signal(inject(ActivatedRoute).snapshot.queryParamMap.has('ended'));
  protected readonly error = signal(this.ended() ? 'Your session has ended. Sign in again.' : '');
  protected readonly emailError = signal('');
  protected readonly passwordError = signal('');

  protected async submit() {
    if (this.busy()) return;
    this.error.set('');
    this.ended.set(false);
    this.emailError.set(!this.email.trim() ? 'Enter your email address.' : !/^\S+@\S+$/.test(this.email.trim()) ? 'Enter a full email address, like name@company.com.' : '');
    this.passwordError.set(this.password ? '' : 'Enter your password.');
    if (this.emailError()) return this.emailBox().nativeElement.focus();
    if (this.passwordError()) return this.passwordBox().nativeElement.focus();

    this.busy.set(true);
    const problem = await this.auth.signIn(this.email.trim(), this.password);
    this.busy.set(false);
    if (problem) this.error.set(problem);
    else await this.router.navigateByUrl('/');
  }
}
