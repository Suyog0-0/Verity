import { Component, input } from '@angular/core';
import { Icon } from '../ui/icon';
import { AskAnswer, columnName, drawnColumn, shown } from './ask-api';

/** Beside its chart, or on its own. The column that is drawn has the colour of the chart. On phones long names wrap, and the first column stays when the rest scrolls. */
@Component({
  selector: 'app-answer-table',
  imports: [Icon],
  template: `@let a = answer();
    <div class="result" tabindex="0" role="region" aria-label="Result table">
      <table>
        <thead><tr>
          @for (c of a.columns; track $index) { <th scope="col" [class.number]="c.type === 'number' && $index > 0"><span [class.drawn]="a.chart && $index === drawnColumn(a)">{{ columnName(c.name) }}</span></th> }
        </tr></thead>
        <tbody>
          @for (row of a.rows; track $index) {
            <tr>@for (value of row; track $index) { <td [class.number]="a.columns[$index].type === 'number' && $index > 0" [class.whitespace-nowrap]="a.columns[$index].type !== 'text'">{{ shown(value, a.columns[$index]) }}</td> }</tr>
          }
        </tbody>
      </table>
    </div>
    @if (a.truncated) { <p class="notice mt-4 bg-marker-tint"><app-icon name="alert" />Only the first {{ a.rows.length.toLocaleString('en-US') }} rows are shown, so there is no chart or total. Ask for something narrower.</p> }
  
  `,
})
export class AnswerTable {
  readonly answer = input.required<AskAnswer>();
  protected readonly columnName = columnName;
  protected readonly drawnColumn = drawnColumn;
  protected readonly shown = shown;
}
