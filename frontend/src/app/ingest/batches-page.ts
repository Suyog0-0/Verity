import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../ui/icon';
import { BatchApi, BatchSummary, Dataset, DATASET_INFO, DATASETS, FileState, fileState, isFinished, messageFrom, whatIsNeeded } from './batch-api';
import { NewBatch } from './new-batch';
import { StatusChip, statusOf } from './status-chip';

type Group = 'open' | 'ready' | 'finished';
interface Row extends BatchSummary {
  group: Group;
  files: { dataset: Dataset; state: FileState }[];
  next: string;
}

@Component({
  imports: [DatePipe, Icon, NewBatch, RouterLink, StatusChip],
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
  protected readonly names = DATASETS;
  protected readonly info = DATASET_INFO;

  protected readonly rows = computed(() => this.batches()?.map((b) => this.row(b)));
  protected readonly filters = computed(() => {
    const rows = this.rows() ?? [];
    const count = (group: Group) => rows.filter((r) => r.group === group).length;
    return [
      { id: 'all' as const, label: 'All', count: rows.length },
      { id: 'open' as const, label: 'Needs files', count: count('open') },
      { id: 'ready' as const, label: 'Ready to finish', count: count('ready') },
      { id: 'finished' as const, label: 'Finished', count: count('finished') },
    ];
  });
  protected readonly shown = computed(() => {
    const wanted = this.query().trim().toLowerCase();
    const rows = (this.rows() ?? []).filter((r) => (this.show() === 'all' || r.group === this.show()) && r.id.startsWith(wanted));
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
      group: done ? 'finished' : b.status === 'ready_to_seal' ? 'ready' : 'open',
      files: b.datasets.map((d) => ({ dataset: d.dataset, state: fileState(d) })),
      next: done ? 'Nothing to do' : whatIsNeeded(b) || 'Review and finish',
    };
  }
}
