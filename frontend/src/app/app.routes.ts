import { Routes } from '@angular/router';
import { signedIn, signedOut } from './core/auth';
import { BatchesPage } from './ingest/batches-page';

export const routes: Routes = [
  { path: 'sign-in', loadComponent: () => import('./ingest/sign-in').then((m) => m.SignIn), canActivate: [signedOut], title: 'Sign in · Verity' },
  { path: '', component: BatchesPage, canActivate: [signedIn], title: 'Batches · Verity', pathMatch: 'full' },
  { path: 'batches/:id', loadComponent: () => import('./ingest/batch-page').then((m) => m.BatchPage), canActivate: [signedIn], title: 'Batch · Verity' },
  { path: 'ask', loadComponent: () => import('./ask/ask-page').then((m) => m.AskPage), canActivate: [signedIn], title: 'Ask · Verity' },
  { path: '**', redirectTo: '' },
];
