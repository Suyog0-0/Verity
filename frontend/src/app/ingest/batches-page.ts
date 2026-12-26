import { DatePipe, Location, NgTemplateOutlet } from '@angular/common';
import { HttpParams } from '@angular/common/http';
import { Component, computed, DestroyRef, inject, input, OnInit, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../ui/icon';
import { BatchApi, BatchSummary, Dataset, DATASET_INFO, DATASETS, DatasetSummary, fileSize, FileState, fileState, isFinished, listOf, messageFrom, shownStatus, whatIsNeeded } from './batch-api';
import { Gate } from './gate';
import { NewBatch } from './new-batch';
import { StatusChip, statusOf } from './status-chip';

const PLACES = 'verity-places';
type Group = 'attention' | 'open' | 'ready' | 'held' | 'finished';
interface Row extends BatchSummary {
  group: Group;
  files: { dataset: Dataset; state: FileState; detail: string; size: string }[];
  next: string;
  /** Why it needs a person, for the few at the top. */
  why: string;
}

/** Where a finished batch still waits for a person: what to do, and why. */
const STUCK: Record<string, [next: string, why: string]> = {
  awaiting_answers: ['Answer the questions', 'Verity found values only you can explain'],
  awaiting_approval: ['Read the cleaning plan', 'Nothing is cleaned until you approve the plan'],
  awaiting_output_review: ['Look at the cleaned result', 'The final checks don’t start until you approve it'],
  ready_for_review: ['Review the result', 'Cleaned, checked and waiting for a decision'],
  load_failed: ['Try the load again', 'Approved, but nothing was loaded'],
  failed: ['See why it failed', 'Preparation failed. The uploaded files are unchanged'],
  blocked: ['See why it stopped', 'Preparation stopped. The uploaded files are unchanged'],
};

/** However it is written: capitals, spaces, dashes and underscores make no difference. */
const plain = (text: string) => text.toLowerCase().replace(/[\s_-]+/g, ' ').trim();
/** “Batch 3f2a…”, “#3f2a…” or a whole address all mean the reference in them. */
const reference = (text: string) => plain(text.match(/[0-9a-f]{8}-[0-9a-f-]{27}/i)?.[0] ?? text).replace(/^(#|batch )\s*(?=[0-9a-f])/, '');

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
  imports: [DatePipe, Gate, Icon, NewBatch, NgTemplateOutlet, RouterLink, StatusChip],
  templateUrl: './batches-page.html',
})
export class BatchesPage implements OnInit {
  private readonly api = inject(BatchApi);
  private readonly gone = inject(DestroyRef);
  private readonly location = inject(Location);
  // From the address, so that a narrowed list survives a reload and the way back.
  readonly group = input<string>();
  readonly find = input<string>();
  readonly order = input<string>();
  private readonly batches = signal<BatchSummary[] | null>(this.api.kept ?? null);
  /** How many needed attention last time, so that their place is kept and nothing jumps when the list arrives. Only the number is stored. */
  protected readonly places = Array.from({ length: Math.min(5, Number(localStorage.getItem(PLACES) ?? 2)) });
  protected readonly loadError = signal('');
  protected readonly checking = signal(false);
  protected readonly show = signal<Group | 'all'>('all');
  protected readonly query = signal('');
  protected readonly oldestFirst = signal(false);
  /** The batch that was just chosen: its gate grows into the one on its own page. */
  protected readonly chosen = signal('');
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
      { id: 'held' as const, label: 'On hold', count: count('held') },
      { id: 'finished' as const, label: 'Finished', count: count('finished') },
    ];
  });
  protected readonly attention = computed(() => (this.rows() ?? []).filter((r) => r.group === 'attention'));
  /** The first few, so the page opens on what to do. The rest are under the filter. */
  protected readonly urgent = computed(() => this.attention().slice(0, this.attention().length > 5 ? 4 : 5));
  protected readonly headline = computed(() => {
    const n = this.attention().length;
    return !this.rows()?.length ? 'Batches' : !n ? 'Nothing needs attention' : `${n} ${n === 1 ? 'batch needs' : 'batches need'} attention`;
  });
  protected readonly shown = computed(() => {
    const wanted = reference(this.query());
    const rows = (this.rows() ?? []).filter((r) => (this.show() === 'all' || r.group === this.show())
      && (plain(r.id).startsWith(wanted) || plain(statusOf(shownStatus(r))[0]).includes(wanted) || r.datasets.some((d) => plain(d.file?.fileName ?? '').includes(wanted))));
    return this.oldestFirst() ? rows.reverse() : rows;
  });

  ngOnInit() {
    this.show.set(this.filters().find((f) => f.id === this.group())?.id ?? 'all');
    this.query.set(this.find() ?? '');
    this.oldestFirst.set(this.order() === 'oldest');
    void this.load();
  }

  protected keep() {
    const fromObject = { ...(this.show() !== 'all' && { group: this.show() }), ...(this.query().trim() && { find: this.query().trim() }), ...(this.oldestFirst() && { order: 'oldest' }) };
    this.location.replaceState('/', new HttpParams({ fromObject }).toString(), this.location.getState()); // the state holds the place on the page
  }

  protected async load() {
    this.loadError.set('');
    this.checking.set(true);
    try {
      this.batches.set(await this.api.list(this.gone));
      localStorage.setItem(PLACES, `${this.urgent().length + (this.attention().length > this.urgent().length ? 1 : 0)}`);
    } catch (e) {
      this.loadError.set(messageFrom(e));
    }
    this.checking.set(false);
  }

  protected clear() {
    this.show.set('all');
    this.query.set('');
    this.keep();
  }

  private row(b: BatchSummary): Row {
    const done = isFinished(b.status);
    const stuck = STUCK[b.stage ?? ''];
    const problem = b.datasets.find((d) => fileState(d) === 'invalid') ?? b.datasets.find((d) => fileState(d) === 'waiting');
    return {
      ...b,
      why: stuck ? stuck[1] : problem ? `${problem.dataset[0].toUpperCase()}${problem.dataset.slice(1)}: ${detail(problem)}` : '',
      group: b.status === 'on_hold' ? 'held' : stuck ? 'attention' : done ? 'finished' : b.status === 'ready_to_seal' ? 'ready'
        : b.datasets.some((d) => ['invalid', 'waiting'].includes(fileState(d))) ? 'attention' : 'open',
      files: b.datasets.map((d) => ({ dataset: d.dataset, state: fileState(d), detail: detail(d), size: d.state === 'valid' && !d.waitingFor.length && d.file ? fileSize(d.file.sizeBytes) : '' })),
      next: b.status === 'on_hold' ? 'See why it’s on hold' : stuck ? stuck[0] : done ? 'View files' : whatIsNeeded(b) || 'Review and finish',
    };
  }
}
