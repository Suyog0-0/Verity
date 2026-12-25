import { DatePipe } from '@angular/common';
import { Component, computed, ElementRef, inject, input, output, signal, viewChild } from '@angular/core';
import { Icon } from '../ui/icon';
import { DATASET_INFO, DatasetState, fileSize, fileState, Upload, UploadStep } from './batch-api';
import { FILE_TYPES, readAs } from './rules';
import { StatusChip, statusOf } from './status-chip';

export type Sending = UploadStep & { file: File };

/** One dataset in a batch: its state, its file, and the place to choose or drop a new one. */
@Component({
  selector: 'app-dataset-row',
  imports: [DatePipe, Icon, StatusChip],
  templateUrl: './dataset-row.html',
  host: {
    class: 'file-row grid',
    '[class.bg-teal-tint]': 'over()',
    '(dragover)': 'over.set(accepts())',
    '(dragleave)': 'left($event)',
    '(drop)': 'dropped($event)',
  },
})
export class DatasetRow {
  readonly data = input.required<DatasetState>();
  /** The newest file, when it was rejected. */
  readonly rejected = input<Upload>();
  readonly sending = input<Sending>();
  readonly problem = input('');
  /** Something worth saying that isn't a problem. */
  readonly note = input('');
  /** Whether files can change at all: false once the batch is finished. */
  readonly open = input.required<boolean>();
  readonly busy = input(false);
  /** False for the only dataset left, because a batch needs at least one. */
  readonly removable = input(true);
  /** How the next dataset down depends on this one. */
  readonly link = input<'met' | 'waiting' | 'later' | null>(null);
  readonly chosen = output<File[]>();
  readonly include = output<boolean>();

  protected readonly readAs = readAs;
  protected readonly types = FILE_TYPES.join();
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly title = viewChild.required<ElementRef<HTMLElement>>('title');
  protected readonly over = signal(false);
  protected readonly size = fileSize;
  protected readonly info = computed(() => DATASET_INFO[this.data().dataset]);
  protected readonly state = computed(() => this.sending()?.name ?? fileState(this.data()));
  protected readonly status = computed(() => statusOf(this.state()));
  protected readonly accepts = computed(() => this.open() && this.data().expected && !this.sending() && !this.busy());
  protected readonly percent = computed(() => {
    const step = this.sending();
    return step?.name === 'uploading' ? step.percent : null;
  });

  protected left(event: DragEvent) {
    if (!this.host.contains(event.relatedTarget as Node | null)) this.over.set(false);
  }

  protected dropped(event: DragEvent) {
    this.over.set(false);
    const files = [...(event.dataTransfer?.files ?? [])];
    if (this.accepts() && files.length) this.chosen.emit(files);
  }

  protected picked(event: Event) {
    const picker = event.target as HTMLInputElement;
    const files = [...(picker.files ?? [])];
    picker.value = ''; // so choosing the same file again still fires
    if (!files.length) return;
    this.title().nativeElement.focus(); // the picker goes away while its file uploads
    this.chosen.emit(files);
  }
}
