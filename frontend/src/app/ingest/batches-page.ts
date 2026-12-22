import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { BatchApi, BatchSummary, Dataset, DATASETS, messageFrom } from './batch-api';
import { StatusChip } from './status-chip';

@Component({
  imports: [DatePipe, RouterLink, StatusChip],
  template: `
    <h1 class="text-2xl font-bold text-navy">Upload batches</h1>
    <p class="mt-1 text-muted">A batch is a set of files that belong together. You review and finish it as one.</p>

    <section class="card mt-6 p-5" aria-labelledby="new-batch">
      <h2 id="new-batch" class="font-semibold text-navy">New batch</h2>
      <fieldset class="mt-3">
        <legend class="text-sm text-muted">Which files will it contain?</legend>
        <div class="mt-2 flex flex-wrap gap-x-6 gap-y-1">
          @for (name of names; track name) {
            <label class="flex min-h-10 cursor-pointer items-center gap-2 text-sm font-medium capitalize">
              <input type="checkbox" class="size-4 accent-teal" [checked]="chosen().includes(name)" (change)="toggle(name)" />{{ name }}
            </label>
          }
        </div>
      </fieldset>
      <p class="mt-1 text-sm text-muted">Policies need customers, and claims need policies: in this batch or already loaded.</p>
      <button class="btn btn-primary mt-4" [disabled]="busy() || !chosen().length" (click)="create()">{{ busy() ? 'Creating…' : 'Create batch' }}</button>
      <p class="mt-3 text-sm text-red empty:hidden" role="alert">{{ error() }}</p>
    </section>

    <h2 class="mt-8 font-semibold text-navy">Recent batches</h2>
    @if (batches(); as list) {
      <ul class="card mt-3 divide-y divide-line">
        @for (batch of list; track batch.id) {
          <li>
            <a class="flex flex-wrap items-center gap-x-4 gap-y-1 px-5 py-3 hover:bg-canvas" [routerLink]="['/batches', batch.id]">
              <span class="font-mono text-sm font-semibold text-navy">{{ batch.id.slice(0, 8) }}</span>
              <span class="text-sm capitalize text-muted">{{ batch.expectedDatasets.join(', ') }}</span>
              <span class="text-sm text-muted sm:ml-auto">{{ batch.createdAt | date: 'd MMM y, HH:mm' }}</span>
              <app-status-chip [value]="batch.status" />
            </a>
          </li>
        } @empty {
          <li class="px-5 py-8 text-center text-sm text-muted">No batches yet. Create your first one above.</li>
        }
      </ul>
    } @else if (loadError()) {
      <div class="card mt-3 p-5 text-sm" role="alert">
        <p class="text-red">{{ loadError() }}</p>
        <button class="btn btn-secondary mt-3" (click)="load()">Try again</button>
      </div>
    } @else {
      <p class="card mt-3 px-5 py-8 text-center text-sm text-muted" role="status">Loading batches…</p>
    }
  `,
})
export class BatchesPage {
  private readonly api = inject(BatchApi);
  private readonly router = inject(Router);
  // Chosen once per page, so pressing the button again after a lost reply can't create a second batch.
  private readonly newId = crypto.randomUUID();
  protected readonly names = DATASETS;
  protected readonly chosen = signal<Dataset[]>([...DATASETS]);
  protected readonly batches = signal<BatchSummary[] | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly loadError = signal('');

  constructor() {
    void this.load();
  }

  protected async load() {
    this.loadError.set('');
    try {
      this.batches.set(await this.api.list());
    } catch (e) {
      this.loadError.set(messageFrom(e));
    }
  }

  protected toggle(name: Dataset) {
    this.chosen.update((c) => (c.includes(name) ? c.filter((n) => n !== name) : [...c, name]));
  }

  protected async create() {
    this.busy.set(true);
    this.error.set('');
    try {
      await this.api.save(this.newId, this.chosen());
      await this.router.navigate(['/batches', this.newId]);
    } catch (e) {
      this.error.set(messageFrom(e));
    } finally {
      this.busy.set(false);
    }
  }
}
