import { Component, computed, input } from '@angular/core';

const STATUSES: Record<string, [label: string, tone: string]> = {
  collecting: ['Collecting files', 'border-blue bg-blue-tint text-blue'],
  waiting_for_dependencies: ['Waiting for dependencies', 'border-amber bg-amber-tint text-amber'],
  ready_to_seal: ['Ready to finish', 'border-teal bg-teal-tint text-teal'],
  sealed: ['Sealed', 'border-slate bg-slate-tint text-slate'],
  ready_for_processing: ['Ready for processing', 'border-green bg-green-tint text-green'],
  loaded: ['Loaded', 'border-green bg-green-tint text-green'],
  missing: ['Missing', 'border-amber bg-amber-tint text-amber'],
  receiving: ['Not finished', 'border-slate bg-slate-tint text-slate'],
  preparing: ['Preparing', 'border-blue bg-blue-tint text-blue'],
  uploading: ['Uploading', 'border-blue bg-blue-tint text-blue'],
  validating: ['Uploaded, validating', 'border-blue bg-blue-tint text-blue'],
  valid: ['Valid', 'border-green bg-green-tint text-green'],
  invalid: ['Invalid', 'border-red bg-red-tint text-red'],
  superseded: ['Superseded', 'border-slate bg-slate-tint text-slate'],
  not_included: ['Not included', 'border-line bg-white text-muted'],
};

@Component({
  selector: 'app-status-chip',
  template: `<span class="inline-block whitespace-nowrap rounded-full border px-2.5 py-0.5 text-xs font-semibold {{ status()[1] }}">{{ status()[0] }}</span>`,
})
export class StatusChip {
  readonly value = input.required<string>();
  protected readonly status = computed(() => STATUSES[this.value()] ?? [this.value(), STATUSES['sealed'][1]]);
}
