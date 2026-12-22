import { Component, ElementRef, input, viewChild } from '@angular/core';

let count = 0;

/** The browser's own modal: it traps focus, closes on Escape and gives focus back to the button that opened it. */
@Component({
  selector: 'app-dialog',
  template: `
    <dialog #box class="sheet" closedby="any" [attr.aria-labelledby]="id">
      <h2 class="text-lg" [id]="id">{{ heading() }}</h2>
      <ng-content />
    </dialog>
  `,
})
export class Dialog {
  readonly heading = input.required<string>();
  protected readonly id = `dialog-${count++}`;
  private readonly box = viewChild.required<ElementRef<HTMLDialogElement>>('box');

  open = () => {
    this.box().nativeElement.showModal();
    this.box().nativeElement.scrollTop = 0; // in a short window, focusing the button scrolls past the heading
  };
  close = () => this.box().nativeElement.close();
}
