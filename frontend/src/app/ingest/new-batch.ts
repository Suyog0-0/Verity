import { Component, computed, inject, signal, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { Dialog } from '../ui/dialog';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { BatchApi, Dataset, DATASET_INFO, DATASETS, listOf, messageFrom } from './batch-api';

@Component({
  selector: 'app-new-batch',
  imports: [Dialog, Doing, Icon],
  template: `
    <app-dialog heading="New batch">
      <p class="mt-1.5 text-muted">A batch is one set of files that belong together. You upload them, check them, then finish them as a set.</p>
      <fieldset class="mt-5">
        <legend class="font-semibold">Which files will it contain?</legend>
        <div class="mt-2 divide-y divide-line rounded-control border border-line">
          @for (name of names; track name) {
            <label class="flex cursor-pointer items-start gap-3 px-4 py-3 hover:bg-canvas has-checked:bg-teal-tint/60">
              <input type="checkbox" class="mt-0.5 size-[1.125rem] shrink-0" [checked]="chosen().includes(name)" (change)="toggle(name)" />
              <span><span class="block font-medium capitalize">{{ name }}</span>
                <span class="text-muted">{{ info[name].about }}{{ info[name].needs ? '. Needs the ' + info[name].needs + ' file.' : '.' }}</span></span>
            </label>
          }
        </div>
      </fieldset>
      <div role="status">
        @if (!chosen().length) { <p class="notice mt-3 bg-marker-tint text-ink"><app-icon name="clock" />Choose at least one file.</p> }
        @else if (absent().length) {
          <p class="notice mt-3 bg-marker-tint text-ink"><app-icon name="clock" />
            <span>You can only finish this batch without {{ list(absent()) }} if {{ absent().length > 1 ? 'they were' : 'that file was' }} loaded earlier.</span></p>
        }
      </div>
      <p class="mt-4 text-muted">Next, you’ll upload the files in any order. You can change this choice until you finish the batch.</p>
      <div role="alert">@if (error()) { <p class="notice mt-3 bg-red-tint text-red"><app-icon name="alert" />{{ error() }}</p> }</div>
      <div class="mt-6 flex flex-col-reverse gap-3 sm:flex-row sm:justify-end">
        <button class="btn btn-secondary" (click)="dialog().close()">Cancel</button>
        <button class="btn btn-primary" [disabled]="busy() || !chosen().length" (click)="create()">
          <app-doing [busy]="busy()" now="Creating…">Create batch</app-doing>
        </button>
      </div>
    </app-dialog>
  `,
})
export class NewBatch {
  private readonly api = inject(BatchApi);
  private readonly router = inject(Router);
  protected readonly dialog = viewChild.required(Dialog);
  // Chosen once per page, so pressing the button again after a lost reply can't create a second batch.
  private readonly newId = crypto.randomUUID();
  protected readonly names = DATASETS;
  protected readonly info = DATASET_INFO;
  protected readonly list = listOf;
  protected readonly chosen = signal<Dataset[]>([...DATASETS]);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  /** Files that a chosen file depends on, but that aren't chosen. */
  protected readonly absent = computed(() =>
    this.chosen().map((name) => DATASET_INFO[name].needs).filter((name): name is Dataset => !!name && !this.chosen().includes(name)));

  open = () => this.dialog().open();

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
