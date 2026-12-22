import { DatePipe } from '@angular/common';
import { Component, computed, inject, input, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Batch, BatchApi, Dataset, DatasetState, MAX_BYTES, messageFrom, UploadStep } from './batch-api';
import { StatusChip } from './status-chip';

@Component({
  imports: [DatePipe, RouterLink, StatusChip],
  templateUrl: './batch-page.html',
})
export class BatchPage implements OnInit {
  private readonly api = inject(BatchApi);
  readonly id = input.required<string>(); // from the route
  protected readonly batch = signal<Batch | null>(null);
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected readonly steps = signal<Partial<Record<Dataset, UploadStep>>>({});
  protected readonly fileErrors = signal<Partial<Record<Dataset, string>>>({});

  protected readonly open = computed(() => !this.batch()?.sealedAt);
  protected readonly uploading = computed(() => Object.values(this.steps()).some(Boolean));
  protected readonly history = computed(() => this.batch()?.uploads.filter((u) => u.status !== 'valid') ?? []);
  /** Why "Finish batch" isn't available yet, in the user's terms. */
  protected readonly blocker = computed(() => {
    const expected = this.batch()?.datasets.filter((d) => d.expected) ?? [];
    const missing = expected.filter((d) => d.state !== 'valid').map((d) => d.dataset);
    if (missing.length) return `Still needed, a valid file for: ${missing.join(', ')}.`;
    const parents = expected.flatMap((d) => d.waitingFor);
    return parents.length ? `Add ${parents.join(' and ')} to this batch: the files you uploaded depend on it.` : '';
  });

  ngOnInit() {
    void this.load();
  }

  protected load = () => this.run(() => this.api.get(this.id()));
  protected seal = () => this.run(() => this.api.seal(this.batch()!));
  protected revise = () => this.run(() => this.api.revise(this.batch()!));
  protected include = (dataset: Dataset, included: boolean) => {
    const names = this.batch()!.datasets.filter((d) => (d.dataset === dataset ? included : d.expected)).map((d) => d.dataset);
    return this.run(() => this.api.save(this.id(), names));
  };

  private async run(action: () => Promise<Batch>) {
    this.busy.set(true);
    this.error.set('');
    try {
      this.batch.set(await action());
    } catch (e) {
      this.error.set(messageFrom(e));
    } finally {
      this.busy.set(false);
    }
  }

  protected async choose(dataset: Dataset, event: Event) {
    const picker = event.target as HTMLInputElement;
    const file = picker.files?.[0];
    picker.value = ''; // so choosing the same file again still fires
    if (!file) return;
    const problem = !file.name.toLowerCase().endsWith('.csv') ? 'Choose a file whose name ends in .csv.'
      : file.size === 0 ? 'That file is empty.'
      : file.size > MAX_BYTES ? 'That file is bigger than 50 MB.' : '';
    this.fileErrors.update((all) => ({ ...all, [dataset]: problem }));
    if (problem) return;
    try {
      this.batch.set(await this.api.upload(this.id(), dataset, file, (step) => this.steps.update((all) => ({ ...all, [dataset]: step }))));
    } catch (e) {
      this.fileErrors.update((all) => ({ ...all, [dataset]: messageFrom(e) }));
    } finally {
      this.steps.update((all) => ({ ...all, [dataset]: undefined }));
    }
  }

  protected chipFor(d: DatasetState): string {
    return this.steps()[d.dataset]?.name ?? (d.expected ? d.state : 'not_included');
  }

  protected percent(dataset: Dataset): number | null {
    const step = this.steps()[dataset];
    return step?.name === 'uploading' ? step.percent : null;
  }

  /** The newest file's rejection, shown until a later file is accepted. */
  protected rejection(d: DatasetState): string {
    const newest = this.batch()!.uploads.find((u) => u.dataset === d.dataset && u.status !== 'receiving');
    if (newest?.status !== 'invalid') return '';
    return `${newest.fileName} was rejected. ${newest.rejectReason}` + (d.current ? ' The earlier valid file is still in use.' : '');
  }

  protected size(bytes: number): string {
    return bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
  }
}
