import { Component, computed, input } from '@angular/core';

/** The life of a batch. Every status belongs to one of these, or is past the last. */
export const STEPS = ['Upload', 'Finish', 'Prepare', 'Review', 'Load'];
/** Whose move it is. "stopped" went wrong, "closed" was ended by a person. */
export type Turn = 'you' | 'verity' | 'stopped' | 'closed' | 'done';
const PLACES: Record<string, [at: number, turn: Turn]> = {
  collecting: [0, 'you'], waiting_for_dependencies: [0, 'you'], uploading: [0, 'verity'], rejected: [0, 'stopped'],
  ready_to_seal: [1, 'you'], on_hold: [1, 'closed'],
  ready_for_processing: [2, 'verity'], failed: [2, 'stopped'], blocked: [2, 'stopped'],
  awaiting_answers: [2, 'you'], awaiting_approval: [2, 'you'], plan_rejected: [2, 'closed'], awaiting_output_review: [2, 'you'], output_rejected: [2, 'closed'],
  ready_for_review: [3, 'you'], result_rejected: [3, 'closed'],
  approved: [4, 'verity'], loading: [4, 'verity'], load_failed: [4, 'stopped'],
  loaded: [5, 'done'],
};
/** Where a shown status is. Before anything is known, no step has been reached. */
export const placeOf = (status: string) => PLACES[status] ?? ([-1, 'verity'] as [number, Turn]);

const UPRIGHTS = [10, 30, 50, 70].map((x) => `M${x - 4} 6h8v68h-8z`);
const ACROSS = 'M-1 62L95 10l4 7.4L3 69.4z';

/**
 * How far a batch is, as a tally: four strokes and a fifth across them once it's loaded.
 * A picture of the status that is also written beside it, so screen readers skip it.
 */
@Component({
  selector: 'app-gate',
  host: { class: 'block', 'aria-hidden': 'true' },
  template: `<svg viewBox="-2 4 104 72" class="gate block size-full">@for (s of strokes(); track s.i) { <path [attr.d]="s.d" [attr.class]="s.look" [style.--i]="s.i" /> }</svg>`,
})
export class Gate {
  readonly status = input.required<string>();
  protected readonly strokes = computed(() => {
    const [at, turn] = placeOf(this.status());
    const look = (i: number) => (i === at ? `now ${turn}` : i > at ? 'later' : i === 4 ? 'last' : 'done');
    const all = [...UPRIGHTS, ACROSS].map((d, i) => ({ i, d, look: look(i) }));
    return at < 4 ? [all[4], ...all.slice(0, 4)] : all; // a stroke that isn't there yet stays behind the others
  });
}
