import { NgTemplateOutlet } from '@angular/common';
import { afterNextRender, Component, ElementRef, inject, Injector, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, NavigationError, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { bootDone, bootFailed } from './boot';
import { Auth } from './core/auth';
import { lateNote } from './core/late';
import { Brand } from './ui/brand';
import { Doing } from './ui/doing';
import { Icon } from './ui/icon';

@Component({
  imports: [Brand, Doing, Icon, NgTemplateOutlet, RouterLink, RouterOutlet],
  selector: 'app-root',
  templateUrl: './app.html',
})
export class App {
  private readonly auth = inject(Auth);
  protected readonly router = inject(Router);
  private readonly main = viewChild<ElementRef<HTMLElement>>('main');
  protected readonly signedIn = signal(false);
  protected readonly email = signal<string | undefined>(undefined);
  /** The short reference of the batch on screen, for the breadcrumb. */
  protected readonly batch = signal('');
  /** The part of the site on screen, or '' for the batches. */
  protected readonly part = signal('');
  protected readonly leaving = signal(false);
  protected readonly lateNote = lateNote;

  constructor() {
    const injector = inject(Injector);
    this.router.events.pipe(filter((e) => e instanceof NavigationError), takeUntilDestroyed()).subscribe((e) => bootFailed(e.url));
    this.router.events.pipe(filter((e) => e instanceof NavigationEnd), takeUntilDestroyed()).subscribe(async (e) => {
      const inside = !e.urlAfterRedirects.startsWith('/sign-in');
      // After moving between pages, start keyboard and screen-reader users at the new page, not the old link.
      if (inside && this.signedIn()) this.main()?.nativeElement.focus({ preventScroll: true }); // the router puts the page where it was, or at its top
      this.signedIn.set(inside);
      afterNextRender(bootDone, { injector }); // not before the page is drawn, or a blank one shows in between
      this.batch.set(e.urlAfterRedirects.match(/^\/(?:activity\/)?batches\/([^/?#]{1,8})/)?.[1] ?? '');
      this.part.set(e.urlAfterRedirects.match(/^\/(ask|activity)(?![^/?#])/)?.[1] ?? '');
      this.email.set(inside ? await this.auth.email().catch(() => undefined) : undefined);
    });
  }

  protected async signOut() {
    if (this.leaving()) return;
    this.leaving.set(true);
    await this.auth.signOut();
    await this.router.navigateByUrl('/sign-in');
    this.leaving.set(false);
  }
}
