import { Component, computed, input } from '@angular/core';
import { Icon, IconName } from '../ui/icon';

type Status = [label: string, tone: string, icon: IconName];
const TEAL = 'text-teal-deep', AMBER = 'text-amber', RED = 'text-red', QUIET = 'text-muted', INK = 'text-ink';
const STATUSES: Record<string, Status> = {
  // Batches
  collecting: ['Collecting files', INK, 'empty'],
  waiting_for_dependencies: ['Waiting for dependencies', AMBER, 'clock'],
  ready_to_seal: ['Ready to finish', TEAL, 'valid'],
  ready_for_processing: ['Finished', INK, 'lock'],
  loaded: ['Loaded', TEAL, 'valid'],
  // Files
  missing: ['Not uploaded', QUIET, 'empty'],
  receiving: ['Not completed', QUIET, 'none'],
  preparing: ['Preparing', INK, 'busy'],
  uploading: ['Uploading', INK, 'busy'],
  validating: ['Validating', INK, 'busy'],
  valid: ['Valid', TEAL, 'valid'],
  waiting: ['Waiting for dependencies', AMBER, 'clock'],
  invalid: ['Invalid', RED, 'alert'],
  superseded: ['Superseded', QUIET, 'none'],
  not_included: ['Not included', QUIET, 'none'],
};
export const statusOf = (value: string): Status => STATUSES[value] ?? [value, QUIET, 'empty'];

/** Every status in the app: always an icon and a word, never colour alone. */
@Component({
  selector: 'app-status-chip',
  imports: [Icon],
  template: `<span class="font-medium {{ status()[1] }}">
    @if (icon()) { <app-icon class="mr-1.5 align-[-0.25em]" [name]="status()[2]" /> }{{ status()[0] }}</span>`,
})
export class StatusChip {
  readonly value = input.required<string>();
  readonly icon = input(true);
  protected readonly status = computed(() => statusOf(this.value()));
}
