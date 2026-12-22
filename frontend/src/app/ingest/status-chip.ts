import { Component, computed, input } from '@angular/core';
import { Icon, IconName } from '../ui/icon';

/** The tone is a text colour and the tint that goes behind it. */
type Status = [label: string, tone: string, icon: IconName];
const TEAL = 'text-teal-deep bg-teal-tint', AMBER = 'text-amber bg-amber-tint', RED = 'text-red bg-red-tint', QUIET = 'text-muted bg-canvas', INK = 'text-ink bg-sunken';
const STATUSES: Record<string, Status> = {
  // Batches
  collecting: ['Collecting files', INK, 'empty'],
  waiting_for_dependencies: ['Waiting for a file', AMBER, 'clock'],
  ready_to_seal: ['Ready to finish', TEAL, 'valid'],
  rejected: ['File rejected', RED, 'alert'],
  ready_for_processing: ['Finished', INK, 'lock'],
  loaded: ['Loaded', TEAL, 'valid'],
  // Preparation
  queued: ['Waiting to start', AMBER, 'clock'],
  running: ['In progress', INK, 'busy'],
  prepared: ['Prepared', TEAL, 'valid'],
  ready_for_review: ['Awaiting review', AMBER, 'clock'],
  // Review and loading
  approved: ['Approved', TEAL, 'check'],
  result_rejected: ['Rejected', RED, 'none'],
  loading: ['Loading', INK, 'busy'],
  load_failed: ['Loading failed', RED, 'alert'],
  failed: ['Failed', RED, 'alert'],
  blocked: ['Stopped', RED, 'alert'],
  // Files
  missing: ['Not uploaded', QUIET, 'empty'],
  receiving: ['Not completed', QUIET, 'none'],
  preparing: ['Preparing', INK, 'busy'],
  uploading: ['Uploading', INK, 'busy'],
  validating: ['Validating', INK, 'busy'],
  valid: ['Valid', TEAL, 'valid'],
  waiting: ['Waiting for a file', AMBER, 'clock'],
  invalid: ['Rejected', RED, 'alert'],
  superseded: ['Replaced', QUIET, 'none'],
  not_included: ['Not included', QUIET, 'none'],
};
export const statusOf = (value: string): Status => STATUSES[value] ?? [value, QUIET, 'empty'];

/** Every status in the app: always a word, never colour alone. */
@Component({
  selector: 'app-status-chip',
  imports: [Icon],
  template: `<span class="inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-xs font-semibold whitespace-nowrap {{ status()[1] }}">
    @if (icon()) { <app-icon class="-ml-0.5 size-4" [name]="status()[2]" /> }{{ status()[0] }}</span>`,
})
export class StatusChip {
  readonly value = input.required<string>();
  /** False where the same icon is already beside it. */
  readonly icon = input(true);
  protected readonly status = computed(() => statusOf(this.value()));
}
