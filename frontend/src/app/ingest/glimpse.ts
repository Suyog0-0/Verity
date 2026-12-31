import { Component, computed, input } from '@angular/core';

/** The first rows of a file, as Verity put them into columns. */
@Component({
  selector: 'app-glimpse',
  template: `
    <div class="overflow-x-auto" tabindex="0" role="region" [attr.aria-label]="says()"><table class="text-left text-sm"><caption class="sr-only">{{ says() }}</caption>
      <thead><tr class="border-b border-edge">@for (n of names(); track $index) { <th scope="col" class="py-1.5 pr-4 font-semibold whitespace-nowrap">{{ n }}</th> }@if (more()) { <th scope="col" class="py-1.5 font-normal whitespace-nowrap text-muted">{{ more() }} more</th> }</tr></thead>
      <tbody>@for (row of rows(); track $index) { <tr class="border-b border-line">@for (v of row; track $index) { <td class="py-1.5 pr-4 whitespace-nowrap">@if (v) { {{ v }} } @else { <span class="text-muted">(blank)</span> }</td> }</tr> }</tbody></table></div>
  `,
})
export class Glimpse {
  readonly names = input.required<string[]>();
  readonly rows = input.required<string[][]>();
  readonly more = input(0);
  protected readonly says = computed(() => `The first rows, in ${this.names().length + this.more()} columns`);
}
