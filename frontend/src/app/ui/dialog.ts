import { Component, ElementRef, input, viewChild } from '@angular/core';

let count = 0;

/** The browser's own modal: it traps focus, closes on Escape and gives focus back to the button that opened it. */
@Component({
  selector: 'app-dialog',
  template: `
    <dialog #box class="sheet" closedby="any" [attr.aria-labelledby]="id">
      <!-- Yellow, because a dialog always waits for the person reading it. -->
      <header class="band is-you -mx-5 -mt-6 mb-6 px-5 py-6 sm:-mx-9 sm:-mt-9 sm:px-9 sm:py-7"><h2 class="display text-4xl leading-none!" [id]="id">{{ heading() }}</h2></header>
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
