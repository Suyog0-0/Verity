import { Component, computed, input, output, signal, viewChild } from '@angular/core';
import { Dialog } from './dialog';

const LIMIT = 1000;

/** Asks once more before a decision is saved, with a note that is optional or, with a `hint`, required. What it means goes between the tags. */
@Component({
  selector: 'app-decision',
  imports: [Dialog],
  template: `
    <app-dialog #box [heading]="heading()">
      <ng-content />
      <label class="mt-4 block font-medium" [attr.for]="field()">{{ label() }}@if (!hint()) { <span class="font-normal text-muted">(optional)</span> }</label>
      <textarea [id]="field()" class="field mt-1 py-2" [rows]="hint() ? 3 : 2" [attr.maxlength]="limit" [required]="!!hint()" [attr.aria-invalid]="missing() || null" [attr.aria-describedby]="field() + '-why'"
                [value]="comment()" (input)="comment.set($any($event.target).value)" (blur)="left.set(true)"></textarea>
      <!-- One line whose words change, so nothing moves while somebody types. -->
      <p [id]="field() + '-why'" class="mt-1 min-h-6 text-muted" [class.text-red]="missing()" aria-live="polite">{{ missing() ? 'Write a few words first, so that the record says why.' : room() < 100 ? room() + ' characters left.' : hint() ? 'Required. ' + hint() : '' }}</p>
      <div class="mt-6 flex flex-col-reverse gap-3 sm:flex-row sm:justify-end">
        <button class="btn btn-secondary" (click)="box.close()">{{ cancel() }}</button>
        <button class="btn btn-primary" [disabled]="!!hint() && !comment().trim()" (click)="box.close(); decided.emit(comment())">{{ confirm() }}</button>
      </div>
    </app-dialog>
  `,
})
export class Decision {
  readonly heading = input.required<string>();
  /** The id of the text box. */
  readonly field = input.required<string>();
  readonly label = input('Note');
  /** What the note is for. With it, the note is required. */
  readonly hint = input('');
  readonly cancel = input.required<string>();
  readonly confirm = input.required<string>();
  readonly decided = output<string>();
  private readonly box = viewChild.required<Dialog>('box');
  protected readonly limit = LIMIT;
  /** Kept when the dialog is closed, so that a note isn't lost when saving fails. */
  protected readonly comment = signal('');
  protected readonly left = signal(false);
  protected readonly missing = computed(() => this.left() && !!this.hint() && !this.comment().trim());
  protected readonly room = computed(() => LIMIT - this.comment().length);

  open() {
    this.left.set(false);
    this.box().open();
  }
}
