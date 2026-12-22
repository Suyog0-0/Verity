import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Auth } from '../core/auth';

@Component({
  imports: [FormsModule],
  template: `
    <form class="card mx-auto mt-8 max-w-sm p-6 sm:mt-16" ngNativeValidate (ngSubmit)="submit()">
      <h1 class="text-xl font-bold text-navy">Sign in</h1>
      <label class="mt-5 block text-sm font-medium">Email
        <input class="field" type="email" name="email" autocomplete="username" required [(ngModel)]="email" />
      </label>
      <label class="mt-4 block text-sm font-medium">Password
        <input class="field" type="password" name="password" autocomplete="current-password" required [(ngModel)]="password" />
      </label>
      <p class="mt-3 text-sm text-red empty:hidden" role="alert">{{ error() }}</p>
      <button class="btn btn-primary mt-5 w-full" [disabled]="busy()">{{ busy() ? 'Signing in…' : 'Sign in' }}</button>
    </form>
  `,
})
export class SignIn {
  private readonly auth = inject(Auth);
  private readonly router = inject(Router);
  protected email = '';
  protected password = '';
  protected readonly busy = signal(false);
  protected readonly error = signal('');

  protected async submit() {
    this.busy.set(true);
    this.error.set('');
    const problem = await this.auth.signIn(this.email, this.password);
    this.busy.set(false);
    if (problem) this.error.set(problem);
    else await this.router.navigateByUrl('/');
  }
}
