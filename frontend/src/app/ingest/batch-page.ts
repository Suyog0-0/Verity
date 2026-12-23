import { DatePipe } from '@angular/common';
import { Component, computed, ElementRef, inject, input, OnInit, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Dialog } from '../ui/dialog';
import { Icon } from '../ui/icon';
import { Batch, BatchApi, Dataset, DatasetState, fileSize, isFinished, listOf, MAX_BYTES, messageFrom, shownStatus, whatIsNeeded } from './batch-api';
import { DatasetRow, Sending } from './dataset-row';
import { Gate, placeOf, STEPS } from './gate';
import { PreparationPanel } from './preparation-panel';
import { StatusChip, statusOf } from './status-chip';

const FIRST_UPLOADS = 5;

@Component({
  imports: [DatasetRow, DatePipe, Dialog, Gate, Icon, PreparationPanel, RouterLink, StatusChip],
  templateUrl: './batch-page.html',
  // A file dropped beside a row would otherwise make the browser leave the page and open it.
  host: { '(document:dragover)': '$event.preventDefault()', '(document:drop)': '$event.preventDefault()', '(window:beforeunload)': 'leaving($event)' },
})
export class BatchPage implements OnInit {
  private readonly api = inject(BatchApi);
  readonly id = input.required<string>(); // from the route
  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');
  protected readonly batch = signal<Batch | null>(null);
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected readonly copied = signal(false);
  protected readonly allUploads = signal(false);
  protected readonly steps = signal<Partial<Record<Dataset, Sending>>>({});
  protected readonly fileErrors = signal<Partial<Record<Dataset, string>>>({});
  protected readonly notes = signal<Partial<Record<Dataset, string>>>({});
  protected readonly size = fileSize;
  protected readonly list = listOf;
  /** From the preparation or its review, once they have loaded. */
  protected readonly stage = signal<string | null>(null);
  /** What came of it, in a sentence. */
  protected readonly outcome = signal('');
  protected readonly status = computed(() => this.uploading() ? 'uploading' : this.stage() === 'loaded' ? 'loaded' : shownStatus({ ...this.batch()!, stage: this.stage() }));

  /** How far the batch is and whose turn it is, which is also the colour of the field. */
  protected readonly place = computed(() => placeOf(this.status()));
  protected readonly life = STEPS;

  protected readonly open = computed(() => !this.batch()?.sealedAt);
  protected readonly finished = computed(() => !!this.batch() && isFinished(this.batch()!.status));
  protected readonly uploading = computed(() => Object.values(this.steps()).some(Boolean));
  protected readonly expected = computed(() => this.batch()?.datasets.filter((d) => d.expected) ?? []);
  protected readonly leftOut = computed(() => this.batch()?.datasets.filter((d) => !d.expected).map((d) => d.dataset) ?? []);
  /** The files that need something get the room. */
  protected readonly shares = computed(() => this.batch()?.datasets.map((d) => (d.expected && !this.finished() ? 'minmax(0, 5fr)' : 'minmax(0, 3fr)')).join(' '));
  protected readonly needed = computed(() => (this.batch() ? whatIsNeeded(this.batch()!) : ''));
  protected readonly title = computed(() => {
    const status = this.status();
    return this.uploading() ? 'Wait for the upload to end' : this.open() ? this.needed() || 'Finish this batch'
      : status === 'ready_for_review' ? 'Review the result' : status === 'loading' ? 'Loading the clean rows' : status !== 'ready_for_processing' ? statusOf(status)[0]
      : !this.stage() || this.stage() === 'queued' ? 'Files are locked' : 'Preparing your files';
  });
  /** The status, where the title doesn't already say it. */
  protected readonly told = computed(() => this.status() !== 'ready_for_processing' && statusOf(this.status())[0] !== this.title());
  /** The file the title asks for. */
  protected readonly wanted = computed(() => this.uploading() ? undefined : ['invalid', 'missing'].map((s) => this.expected().find((d) => d.state === s)).find(Boolean)?.dataset);
  protected readonly validCount = computed(() => this.expected().filter((d) => d.state === 'valid').length);
  protected readonly waiting = computed(() => [...new Set(this.expected().flatMap((d) => d.waitingFor))]);
  protected readonly uploads = computed(() => this.batch()?.uploads.slice(0, this.allUploads() ? undefined : FIRST_UPLOADS) ?? []);

  ngOnInit() {
    void this.load();
  }

  protected load = () => this.run(() => this.api.get(this.id()));
  protected seal = () => this.lock(() => this.api.seal(this.batch()!));
  protected revise = () => this.lock(() => this.api.revise(this.batch()!));
  protected include = (dataset: Dataset, included: boolean) => {
    const names = this.batch()!.datasets.filter((d) => (d.dataset === dataset ? included : d.expected)).map((d) => d.dataset);
    return this.run(() => this.api.save(this.id(), names));
  };

  /** The button that was pressed is replaced, so keyboard focus moves to the panel that says what happened. */
  private async lock(action: () => Promise<Batch>) {
    await this.run(action);
    if (!this.error()) { this.stage.set(null); this.outcome.set(''); } // they were about the revision before
    this.panel()?.nativeElement.focus();
  }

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

  /** The same file box as in its row, so what happens next shows there. */
  protected pick(dataset: Dataset) {
    document.getElementById(`file-${dataset}`)?.click();
  }

  /** Closing or reloading the page would lose a file that's still on its way, so the browser asks first. */
  protected leaving(event: Event) {
    if (this.uploading()) event.preventDefault();
  }

  protected async choose(dataset: Dataset, files: File[]) {
    const [file] = files;
    const problem = files.length > 1 ? 'Drop one file at a time.'
      : !file.name.toLowerCase().endsWith('.csv') ? `${file.name} isn’t a CSV file. Choose a file whose name ends in .csv.`
      : file.size === 0 ? `${file.name} is empty. Choose a file with a header and rows.`
      : file.size > MAX_BYTES ? `${file.name} is ${fileSize(file.size)}. The limit is 50 MB.` : '';
    this.fileErrors.update((all) => ({ ...all, [dataset]: problem }));
    this.notes.update((all) => ({ ...all, [dataset]: '' }));
    if (problem) return;
    let sent = false;
    try {
      this.batch.set(await this.api.upload(this.id(), dataset, file, (step) => {
        sent ||= step.name === 'uploading';
        this.steps.update((all) => ({ ...all, [dataset]: { ...step, file } }));
      }));
      // The API asks for the bytes unless this exact file is already the accepted one.
      if (!sent) this.notes.update((all) => ({ ...all, [dataset]: `${file.name} has the same contents as the file already here, so nothing changed.` }));
    } catch (e) {
      this.fileErrors.update((all) => ({ ...all, [dataset]: messageFrom(e) }));
    } finally {
      this.steps.update((all) => ({ ...all, [dataset]: undefined }));
    }
  }

  protected async copyId() {
    await navigator.clipboard.writeText(this.id());
    this.copied.set(true);
    setTimeout(() => this.copied.set(false), 2000);
  }

  /** The newest file, if it was rejected in this revision. Shown until a later file is accepted. */
  protected rejected(d: DatasetState) {
    const newest = this.batch()!.uploads.find((u) => u.dataset === d.dataset && u.status !== 'receiving');
    return newest?.status === 'invalid' && newest.revision === this.batch()!.revision ? newest : undefined;
  }

  /** How the dataset below depends on this one: null when it isn't in the batch. */
  protected link(index: number): 'met' | 'waiting' | 'later' | null {
    const next = this.batch()!.datasets[index + 1];
    return !next?.expected ? null : next.waitingFor.length ? 'waiting' : next.current ? 'met' : 'later';
  }
}
