import { DatePipe } from '@angular/common';
import { Component, computed, DestroyRef, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../ui/icon';
import { Batch, BatchApi, BatchSummary, Dataset, DATASET_INFO, DATASETS, FileState, fileState, isFinished, messageFrom, whatIsNeeded } from './batch-api';
import { NewBatch } from './new-batch';
import { StatusChip, statusOf } from './status-chip';

type Group = 'open' | 'ready' | 'finished';
interface Row extends BatchSummary {
  /** Undefined while the batch's files are still being read. */
  group?: Group;
  files: { dataset: Dataset; state: FileState | null }[];
  next: string;
}

@Component({
  imports: [DatePipe, Icon, NewBatch, RouterLink, StatusChip],
  templateUrl: './batches-page.html',
})
export class BatchesPage {
  private readonly api = inject(BatchApi);
  private readonly batches = signal<BatchSummary[] | null>(null);
  /** The list has no file details, so each open batch is read once. A finished batch needs no reading: all its files are valid. */
  private readonly details = signal<Record<string, Batch | 'failed'>>({});
  private readonly destroyed = inject(DestroyRef);
  protected readonly loadError = signal('');
  protected readonly show = signal<Group | 'all'>('all');
  protected readonly query = signal('');
  protected readonly oldestFirst = signal(false);
  protected readonly statusOf = statusOf;
  protected readonly names = DATASETS;
  protected readonly info = DATASET_INFO;

  protected readonly rows = computed(() => this.batches()?.map((b) => this.row(b)));
  /** Every batch's files have been read, so the filters are complete. */
  protected readonly settled = computed(() => (this.rows() ?? []).every((r) => r.group));
  protected readonly filters = computed(() => {
    const rows = this.rows() ?? [];
    const count = (group: Group) => (this.settled() ? rows.filter((r) => r.group === group).length : null);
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
      const batches = await this.api.list();
      this.batches.set(batches);
      const unread = batches.filter((b) => !isFinished(b.status)).map((b) => b.id);
      const readNext = async () => {
        for (let id = unread.shift(); id && !this.destroyed.destroyed; id = unread.shift()) {
          const detail = await this.api.get(id).catch(() => 'failed' as const);
          this.details.update((all) => ({ ...all, [id!]: detail }));
        }
      };
      // shortcut: three at a time, because the API has five database connections. Add file states to the list endpoint if this gets slow.
      await Promise.all([readNext(), readNext(), readNext()]);
    } catch (e) {
      this.loadError.set(messageFrom(e));
    }
  }

  protected clear() {
    this.show.set('all');
    this.query.set('');
  }

  private row(b: BatchSummary): Row {
    const detail = this.details()[b.id];
    const done = isFinished(b.status);
    const files = DATASETS.map((dataset) => {
      if (!b.expectedDatasets.includes(dataset)) return { dataset, state: 'not_included' as const };
      if (done) return { dataset, state: 'valid' as const };
      return { dataset, state: detail && detail !== 'failed' ? fileState(detail.datasets.find((d) => d.dataset === dataset)!) : null };
    });
    if (done) return { ...b, group: 'finished', files, next: 'Nothing to do' };
    if (!detail) return { ...b, files, next: '' };
    if (detail === 'failed') return { ...b, group: 'open', files, next: 'Open to see its files' };
    return { ...b, status: detail.status, group: detail.status === 'ready_to_seal' ? 'ready' : 'open', files, next: whatIsNeeded(detail) || 'Review and finish' };
  }
}
