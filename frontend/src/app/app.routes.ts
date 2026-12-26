import { ActivatedRouteSnapshot, BaseRouteReuseStrategy, Routes } from '@angular/router';
import { signedIn, signedOut } from './core/auth';
import { BatchesPage } from './ingest/batches-page';

/** With its reference, so that tabs and the history can tell batches apart. */
const batchTitle = (words: string) => (route: ActivatedRouteSnapshot) => `${words} ${route.params['id'].slice(0, 8)} · Verity`;

export const routes: Routes = [
  { path: 'sign-in', loadComponent: () => import('./ingest/sign-in').then((m) => m.SignIn), canActivate: [signedOut], title: 'Sign in · Verity' },
  { path: '', component: BatchesPage, canActivate: [signedIn], title: 'Batches · Verity', pathMatch: 'full' },
  { path: 'batches/:id', loadComponent: () => import('./ingest/batch-page').then((m) => m.BatchPage), canActivate: [signedIn], title: batchTitle('Batch') },
  { path: 'ask', loadComponent: () => import('./ask/ask-page').then((m) => m.AskPage), canActivate: [signedIn], title: 'Ask · Verity' },
  { path: 'activity', loadComponent: () => import('./activity/activity-page').then((m) => m.ActivityPage), canActivate: [signedIn], title: 'Activity · Verity' },
  { path: 'activity/batches/:id', loadComponent: () => import('./activity/batch-activity-page').then((m) => m.BatchActivityPage), canActivate: [signedIn], title: batchTitle('Activity of batch') },
  { path: 'activity/emails', loadComponent: () => import('./activity/emails-page').then((m) => m.EmailsPage), canActivate: [signedIn], title: 'Emails · Verity' },
  { path: 'activity/emails/:id', loadComponent: () => import('./activity/email-page').then((m) => m.EmailPageView), canActivate: [signedIn], title: 'Email · Verity' },
  { path: '**', redirectTo: '' },
];

/** Opens a new page for another batch or email. Angular would keep the old one on screen under the new address. */
export class NewPagePerId extends BaseRouteReuseStrategy {
  override shouldReuseRoute(next: ActivatedRouteSnapshot, now: ActivatedRouteSnapshot) {
    return super.shouldReuseRoute(next, now) && next.params['id'] === now.params['id'];
  }
}
