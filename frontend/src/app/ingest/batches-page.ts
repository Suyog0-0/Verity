import { DatePipe, NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../ui/icon';
import { BatchApi, BatchSummary, Dataset, DATASET_INFO, DATASETS, DatasetSummary, fileSize, FileState, fileState, isFinished, listOf, messageFrom, shownStatus, whatIsNeeded } from './batch-api';
import { NewBatch } from './new-batch';
import { StatusChip, statusOf } from './status-chip';

type Group = 'attention' | 'open' | 'ready' | 'finished';
interface Row extends BatchSummary {
  group: Group;
  files: { dataset: Dataset; state: FileState; detail: string; size: string }[];
  next: string;
}

/** The one line about a file that saves opening the batch. */
function detail(d: DatasetSummary): string {
  switch (fileState(d)) {
    case 'valid': return d.file?.fileName ?? 'Valid';
    case 'waiting': return `Valid, waiting for ${listOf(d.waitingFor)}`;
    case 'invalid': return d.file?.rejectReason ?? 'Rejected';
    case 'uploading': return `Uploading ${d.file?.fileName ?? ''}`;
    default: return statusOf(fileState(d))[0];
  }
}

@Component({
  imports: [DatePipe, Icon, NewBatch, NgTemplateOutlet, RouterLink, StatusChip],
  templateUrl: './batches-page.html',
})
export class BatchesPage {
  private readonly api = inject(BatchApi);
  private readonly batches = signal<BatchSummary[] | null>(null);
  protected readonly loadError = signal('');
  protected readonly show = signal<Group | 'all'>('all');
  protected readonly query = signal('');
  protected readonly oldestFirst = signal(false);
  protected readonly statusOf = statusOf;
  protected readonly shownStatus = shownStatus;
  protected readonly names = DATASETS;
  protected readonly info = DATASET_INFO;

  protected readonly rows = computed(() => this.batches()?.map((b) => this.row(b)));
  protected readonly filters = computed(() => {
    const rows = this.rows() ?? [];
    const count = (group: Group) => rows.filter((r) => r.group === group).length;
    return [
      { id: 'all' as const, label: 'All', count: rows.length },
      { id: 'attention' as const, label: 'Needs attention', count: count('attention') },
      { id: 'open' as const, label: 'Collecting', count: count('open') },
      { id: 'ready' as const, label: 'Ready to finish', count: count('ready') },
      { id: 'finished' as const, label: 'Finished', count: count('finished') },
    ];
  });
  protected readonly shown = computed(() => {
    const wanted = this.query().trim().toLowerCase();
    const rows = (this.rows() ?? []).filter((r) => (this.show() === 'all' || r.group === this.show())
      && (r.id.startsWith(wanted) || r.datasets.some((d) => d.file?.fileName.toLowerCase().includes(wanted))));
    return this.oldestFirst() ? rows.reverse() : rows;
  });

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

  protected clear() {
    this.show.set('all');
    this.query.set('');
  }

  private row(b: BatchSummary): Row {
    const done = isFinished(b.status);
    return {
      ...b,
      group: done ? 'finished' : b.status === 'ready_to_seal' ? 'ready'
        : b.datasets.some((d) => ['invalid', 'waiting'].includes(fileState(d))) ? 'attention' : 'open',
      files: b.datasets.map((d) => ({ dataset: d.dataset, state: fileState(d), detail: detail(d), size: d.state === 'valid' && !d.waitingFor.length && d.file ? fileSize(d.file.sizeBytes) : '' })),
      next: b.stage === 'ready_for_review' ? 'Review the result' : done ? 'View files' : whatIsNeeded(b) || 'Review and finish',
    };
  }
}
