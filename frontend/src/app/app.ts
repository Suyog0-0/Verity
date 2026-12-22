import { Component, inject } from '@angular/core';
import { Router, RouterLink, RouterOutlet } from '@angular/router';
import { Auth } from './core/auth';

@Component({
  imports: [RouterLink, RouterOutlet],
  selector: 'app-root',
  templateUrl: './app.html',
})
export class App {
  private readonly auth = inject(Auth);
  protected readonly router = inject(Router);

  protected async signOut() {
    await this.auth.signOut();
    await this.router.navigateByUrl('/sign-in');
  }
}
