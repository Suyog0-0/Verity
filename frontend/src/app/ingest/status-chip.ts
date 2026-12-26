import { Component, computed, input } from '@angular/core';
import { Icon, IconName } from '../ui/icon';

/** The tone is a class from styles.css, so a status reads well on white and on the deep field. */
type Status = [label: string, tone: string, icon: IconName];
const OK = 'tone-ok', WAIT = 'tone-wait', BAD = 'tone-bad', QUIET = 'tone-quiet', INK = '';
const STATUSES: Record<string, Status> = {
  // Batches
  collecting: ['Collecting files', INK, 'empty'],
  waiting_for_dependencies: ['Waiting for a file', WAIT, 'clock'],
  ready_to_seal: ['Ready to finish', OK, 'valid'],
  on_hold: ['On hold', WAIT, 'lock'],
  rejected: ['File rejected', BAD, 'alert'],
  ready_for_processing: ['Finished', INK, 'lock'],
  loaded: ['Loaded', OK, 'valid'],
  // Preparation
  queued: ['Waiting to start', WAIT, 'clock'],
  running: ['In progress', INK, 'busy'],
  awaiting_answers: ['Questions for you', WAIT, 'clock'],
  awaiting_approval: ['Plan to approve', WAIT, 'clock'],
  plan_rejected: ['Plan rejected', BAD, 'none'],
  awaiting_output_review: ['Result to approve', WAIT, 'clock'],
  output_rejected: ['Result rejected', BAD, 'none'],
  prepared: ['Prepared', OK, 'valid'],
  ready_for_review: ['Awaiting review', WAIT, 'clock'],
  // Review and loading
  approved: ['Approved', OK, 'check'],
  result_rejected: ['Rejected', BAD, 'none'],
  loading: ['Loading', INK, 'busy'],
  load_failed: ['Loading failed', BAD, 'alert'],
  failed: ['Failed', BAD, 'alert'],
  blocked: ['Stopped', BAD, 'alert'],
  // Activity: where a batch or one of its stages is
  waiting_person: ['Your turn', WAIT, 'clock'],
  waiting_worker: ['Waiting for a worker', WAIT, 'clock'],
  retry_scheduled: ['Will try again', WAIT, 'clock'],
  interrupted: ['Cut off', QUIET, 'clock'],
  cancelled: ['Dropped', QUIET, 'none'],
  stage_done: ['Done', OK, 'valid'],
  pending: ['Not started', QUIET, 'empty'],
  not_needed: ['Not needed', QUIET, 'none'],
  not_reached: ['Not reached', QUIET, 'empty'],
  // Emails. "Sent" means accepted by the mail server: nothing here can know about delivery.
  mail_queued: ['Queued', WAIT, 'clock'],
  mail_sending: ['Sending', INK, 'busy'],
  mail_retry: ['Will try again', WAIT, 'clock'],
  mail_sent: ['Sent', OK, 'check'],
  mail_failed: ['Failed', BAD, 'alert'],
  // Workers
  worker_running: ['Running', INK, 'busy'],
  worker_idle: ['Idle', OK, 'check'],
  worker_offline: ['Offline', QUIET, 'none'],
  worker_unknown: ['Unknown', QUIET, 'empty'],
  worker_unavailable: ['Unavailable', QUIET, 'alert'],
  // Files
  missing: ['Not uploaded', QUIET, 'empty'],
  receiving: ['Not completed', QUIET, 'none'],
  preparing: ['Preparing', INK, 'busy'],
  uploading: ['Uploading', INK, 'busy'],
  validating: ['Validating', INK, 'busy'],
  valid: ['Valid', OK, 'valid'],
  waiting: ['Waiting for a file', WAIT, 'clock'],
  invalid: ['Rejected', BAD, 'alert'],
  superseded: ['Replaced', QUIET, 'none'],
  not_included: ['Not included', QUIET, 'none'],
};
export const statusOf = (value: string): Status => STATUSES[value] ?? [value, QUIET, 'empty'];

/** Every status in the app: always a word, never colour alone. */
@Component({
  selector: 'app-status-chip',
  imports: [Icon],
  template: `<span class="tone text-xs leading-6! {{ status()[1] }}">
    @if (icon()) { <app-icon class="size-4" [name]="status()[2]" /> }{{ status()[0] }}</span>`,
})
export class StatusChip {
  readonly value = input.required<string>();
  /** False where the same icon is already beside it. */
  readonly icon = input(true);
  protected readonly status = computed(() => statusOf(this.value()));
}
