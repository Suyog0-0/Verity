import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, ElementRef, inject, input, linkedSignal, OnInit, signal, viewChild } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Dialog } from '../ui/dialog';
import { Doing } from '../ui/doing';
import { Icon } from '../ui/icon';
import { Batch, BatchApi, BatchSummary, Dataset, DatasetState, fileSize, isFinished, listOf, MAX_BYTES, messageFrom, Preparation, shownStatus, whatIsNeeded } from './batch-api';
import { DatasetRow, Sending } from './dataset-row';
import { Gate, placeOf } from './gate';
import { Path } from './path';
import { Ahead, PreparationPanel, YOURS } from './preparation-panel';
import { ReviewApi } from './review-api';
import { FILE_TYPES } from './rules';
import { StatusChip, statusOf } from './status-chip';

const FIRST_UPLOADS = 5;

@Component({
  imports: [DatasetRow, DatePipe, Dialog, Doing, Gate, Icon, Path, PreparationPanel, RouterLink, StatusChip],
  templateUrl: './batch-page.html',
  // A file dropped beside a row would otherwise make the browser leave the page and open it.
  host: { '(document:dragover)': '$event.preventDefault()', '(document:drop)': '$event.preventDefault()', '(window:beforeunload)': 'leaving($event)' },
})
export class BatchPage implements OnInit {
  private readonly api = inject(BatchApi);
  private readonly reviews = inject(ReviewApi);
  private readonly gone = inject(DestroyRef);
  readonly id = input.required<string>(); // from the route
  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');
  protected readonly batch = signal<Batch | null>(null);
  protected readonly error = signal('');
  /** What is being done right now, or ''. */
  protected readonly doing = signal<'' | 'load' | 'seal' | 'revise' | 'include'>('');
  protected readonly busy = computed(() => !!this.doing());
  /** What the list said about this batch, until the batch itself is here. */
  protected known?: BatchSummary;
  /** Asked for together with a batch that is known to be finished, because its page needs them next. */
  protected ahead?: Ahead;
  protected readonly copied = signal(false);
  protected readonly allUploads = signal(false);
  protected readonly steps = signal<Partial<Record<Dataset, Sending>>>({});
  protected readonly fileErrors = signal<Partial<Record<Dataset, string>>>({});
  /** A file that is being added or left out. */
  private readonly wish = signal<{ dataset: Dataset; included: boolean } | null>(null);
  protected readonly files = computed(() => this.batch()?.datasets.map((d) => (d.dataset === this.wish()?.dataset ? { ...d, expected: this.wish()!.included } : d)) ?? []);
  protected readonly notes = signal<Partial<Record<Dataset, string>>>({});
  protected readonly size = fileSize;
  protected readonly list = listOf;
  /** From the batch, then from the preparation or its review, which keep it up to date. */
  protected readonly stage = linkedSignal(() => this.batch()?.stage ?? null);
  /** What came of it, in a sentence. Null until the preparation is here. */
  protected readonly outcome = signal<string | null>(null);
  /** Undefined until it has been read, and null if that failed. */
  protected readonly preparation = signal<Preparation | null | undefined>(undefined);
  protected readonly status = computed(() => this.uploading() ? 'uploading' : this.stage() === 'loaded' ? 'loaded' : shownStatus({ ...this.batch()!, stage: this.stage() }));

  /** How far the batch is and whose turn it is, which is also the colour of the field. */
  protected readonly place = computed(() => placeOf(this.status()));
  protected readonly placeOf = placeOf;
  protected readonly shownStatus = shownStatus;
  protected readonly isFinished = isFinished;
  protected readonly waits = YOURS;

  protected readonly open = computed(() => !this.batch()?.sealedAt && this.batch()?.status !== 'on_hold');
  protected readonly finished = computed(() => !!this.batch() && isFinished(this.batch()!.status));
  protected readonly uploading = computed(() => Object.values(this.steps()).some(Boolean));
  protected readonly expected = computed(() => this.batch()?.datasets.filter((d) => d.expected) ?? []);
  protected readonly leftOut = computed(() => this.batch()?.datasets.filter((d) => !d.expected).map((d) => d.dataset) ?? []);
  /** The files that need something get the room. */
  protected readonly shares = computed(() => this.files().map((d) => (d.expected && !this.finished() ? 'minmax(0, 5fr)' : 'minmax(0, 3fr)')).join(' '));
  protected readonly needed = computed(() => (this.batch() ? whatIsNeeded(this.batch()!) : ''));
  protected readonly title = computed(() => {
    const status = this.status();
    return this.uploading() ? 'Wait for the upload to end' : this.open() ? this.needed() || 'Finish this batch'
      : status === 'awaiting_answers' ? 'Answer Verity’s questions' : status === 'awaiting_approval' ? 'Approve the cleaning plan' : status === 'awaiting_output_review' ? 'Approve the cleaned result' : status === 'ready_for_review' ? 'Review the result' : status === 'loading' ? 'Loading the clean rows' : status !== 'ready_for_processing' ? statusOf(status)[0]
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
    const id = this.id();
    this.known = this.api.kept?.find((b) => b.id === id);
    if (this.known && isFinished(this.known.status)) this.ahead = { run: this.api.preparation(id, this.gone).catch(() => null), review: this.reviews.get(id, this.gone).catch(() => null) };
    void this.load();
  }

  protected load = () => this.run('load', () => this.api.get(this.id(), this.gone));
  protected seal = () => this.lock('seal', () => this.api.seal(this.batch()!));
  protected revise = () => this.lock('revise', () => this.api.revise(this.batch()!));
  /** Shown at once, because it can be undone. The title and Finish batch wait for the server. */
  protected include = async (dataset: Dataset, included: boolean) => {
    const names = this.batch()!.datasets.filter((d) => (d.dataset === dataset ? included : d.expected)).map((d) => d.dataset);
    this.wish.set({ dataset, included });
    this.fileErrors.update((all) => ({ ...all, [dataset]: '' }));
    await this.run('include', () => this.api.save(this.id(), names));
    this.wish.set(null);
    if (!this.error()) return;
    this.fileErrors.update((all) => ({ ...all, [dataset]: `This didn’t change. ${this.error()}` })); // said beside the button that was pressed
    this.error.set('');
  };

  /** The button that was pressed is replaced, so keyboard focus moves to the panel that says what happened. */
  private async lock(name: 'seal' | 'revise', action: () => Promise<Batch>) {
    this.ahead = undefined;
    this.preparation.set(undefined); // it was about the revision before
    await this.run(name, action);
    if (!this.error()) this.outcome.set(null); // it was about the revision before
    this.panel()?.nativeElement.focus();
  }

  private async run(name: 'load' | 'seal' | 'revise' | 'include', action: () => Promise<Batch>) {
    this.doing.set(name);
    this.error.set('');
    try {
      this.batch.set(await action());
    } catch (e) {
      this.error.set(messageFrom(e));
    } finally {
      this.doing.set('');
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
      : !FILE_TYPES.some((t) => file.name.toLowerCase().endsWith(t)) ? `Verity can’t read ${file.name}. Choose a file whose name ends in ${FILE_TYPES.slice(0, -1).join(', ')} or ${FILE_TYPES.at(-1)}.`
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
