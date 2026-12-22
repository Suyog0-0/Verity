import { Routes } from '@angular/router';
import { signedIn } from './core/auth';
import { BatchPage } from './ingest/batch-page';
import { BatchesPage } from './ingest/batches-page';
import { SignIn } from './ingest/sign-in';

export const routes: Routes = [
  { path: 'sign-in', component: SignIn, title: 'Sign in · Verity' },
  { path: '', component: BatchesPage, canActivate: [signedIn], title: 'Batches · Verity', pathMatch: 'full' },
  { path: 'batches/:id', component: BatchPage, canActivate: [signedIn], title: 'Batch · Verity' },
  { path: '**', redirectTo: '' },
];
