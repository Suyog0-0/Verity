import { afterRenderEffect, Component, computed, DestroyRef, ElementRef, inject, input, signal, viewChild } from '@angular/core';
import { BarChart, LineChart } from 'echarts/charts';
import { GridComponent, TooltipComponent } from 'echarts/components';
import { init, use } from 'echarts/core';
import { SVGRenderer } from 'echarts/renderers';
import { AskAnswer, columnName, drawnColumn, isYear, shown } from './ask-api';

const LINE = 17;
const longest = (texts: string[]) => Math.max(...texts.map((t) => t.length));

use([BarChart, LineChart, GridComponent, TooltipComponent, SVGRenderer]);

/** One series in one colour, named by its title, so there is no legend. The table next to it holds the same numbers, for anyone who can't use the picture. */
@Component({
  selector: 'app-answer-chart',
  template: `<h3 id="chart-title">{{ title() }}</h3>
    <div #box class="mt-4" tabindex="0" role="img" aria-labelledby="chart-title" [attr.aria-description]="description()" [style.height.px]="height()" (keydown)="step($event)" (blur)="point(-1)"></div>`,
})
export class AnswerChart {
  readonly answer = input.required<AskAnswer>();
  private readonly box = viewChild.required<ElementRef<HTMLElement>>('box');
  private readonly width = signal(0);
  private chart?: ReturnType<typeof init>;
  private at = -1;

  private readonly line = computed(() => this.answer().chart === 'line');
  private readonly number = computed(() => drawnColumn(this.answer()));
  protected readonly title = computed(() => {
    const { columns } = this.answer();
    return `${columnName(columns[this.number()].name)} by ${columnName(columns[0].name).toLowerCase()}`;
  });
  protected readonly description = computed(() => `${this.line() ? 'Line' : 'Bar'} chart. ${this.answer().headline} The arrow keys read one value at a time, and the table has them all.`);
  private readonly names = computed(() => this.answer().rows.map((r) => shown(r[0], this.answer().columns[0])));
  private readonly texts = computed(() => this.answer().rows.map((r) => shown(r[this.number()], this.answer().columns[this.number()])));
  /** Above a bar: what the value leaves for the name, and the lines the longest name needs there. Two names that begin alike must not be cut to the same words. */
  private readonly room = computed(() => this.width() - longest(this.texts()) * 8.5 - 16);
  private readonly lines = computed(() => Math.min(3, Math.ceil((longest(this.names()) * 7.5) / this.room()) || 1));
  protected readonly height = computed(() => (this.line() ? (this.width() < 560 ? 260 : 340) : this.answer().rows.length * (29 + this.lines() * LINE)));

  constructor() {
    const resize = new ResizeObserver(([entry]) => this.width.set(Math.round(entry.contentRect.width)));
    inject(DestroyRef).onDestroy(() => {
      resize.disconnect();
      this.chart?.dispose();
    });
    afterRenderEffect(() => {
      const element = this.box().nativeElement;
      resize.observe(element);
      if (!this.width()) return; // measured first, so it is drawn once and at the right size
      this.chart ??= init(element, null, { renderer: 'svg' });
      this.chart.resize({ width: this.width(), height: this.height() });
      this.chart.setOption(this.options(), true);
      this.at = -1;
    });
  }

  /** What the pointer does on hover, for the keyboard. */
  protected step(event: KeyboardEvent) {
    const move = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[event.key];
    if (event.key === 'Escape') this.point(-1);
    if (!move) return;
    event.preventDefault();
    this.point(Math.min(this.answer().rows.length - 1, Math.max(0, this.at + move)));
  }

  protected point(at: number) {
    this.at = at;
    if (!this.chart) return;
    if (at < 0) return this.chart.dispatchAction({ type: 'hideTip' });
    // By place, because a missing value has no mark to point at.
    const [x, y] = this.chart.convertToPixel({ gridIndex: 0 }, this.line() ? [at, 0] : [0, at]);
    this.chart.dispatchAction(this.line() ? { type: 'showTip', x, y: this.height() / 2 } : { type: 'showTip', x: this.width() / 2, y });
  }

  private options() {
    const { rows, columns } = this.answer();
    const css = getComputedStyle(document.documentElement);
    const colour = (name: string) => css.getPropertyValue(`--color-${name}`).trim();
    const text = { color: colour('muted'), fontFamily: css.getPropertyValue('--font-sans'), fontSize: 13 };
    const column = columns[this.number()];
    const [names, texts] = [this.names(), this.texts()];
    const drawn = rows.map((r) => r[this.number()] as number | null);
    const known = drawn.filter((value) => value !== null);
    const [low, high] = [Math.min(...known), Math.max(...known)];
    const common = {
      animation: false,
      tooltip: {
        trigger: 'axis' as const, confine: true, padding: [8, 12], borderColor: colour('edge'), borderRadius: 2, backgroundColor: '#fff', extraCssText: 'box-shadow: none; font-variant-numeric: tabular-nums; max-width: calc(100vw - 3rem); white-space: normal',
        textStyle: { ...text, color: colour('ink') }, valueFormatter: (value: unknown) => shown(typeof value === 'number' ? value : null, column),
      },
    };
    const series = { name: columnName(column.name), color: colour('teal') };

    if (this.line()) {
      // Ticks are round, so a short form is still exact. Every other place writes the number in full.
      const large = Math.max(-low, high) >= 100_000;
      const tick = (value: number) => value.toLocaleString('en-US', large ? { notation: 'compact', maximumSignificantDigits: 4 } : { useGrouping: !isYear(value, column), maximumSignificantDigits: 6 }) + column.unit;
      return {
        ...common,
        grid: { left: 0, right: 20, top: 24, bottom: 0, outerBoundsMode: 'same' as const },
        xAxis: { type: 'category' as const, data: names, boundaryGap: false, axisTick: { show: false }, axisLine: { lineStyle: { color: colour('edge') } }, axisLabel: { ...text, margin: 12, hideOverlap: true } },
        yAxis: { type: 'value' as const, splitNumber: 4, splitLine: { lineStyle: { color: colour('sunken') } }, axisLabel: { ...text, margin: 12, formatter: tick } },
        series: [{
          ...series, type: 'line' as const, lineStyle: { width: 2 }, symbol: 'circle', showAllSymbol: true,
          data: drawn.map((value, i) => {
            // The two the headline names carry their number. The label of the first point keeps clear of the axis.
            const named = value !== null && low < high && (value === high || value === low);
            const alone = (drawn[i - 1] ?? null) === null && (drawn[i + 1] ?? null) === null; // between two gaps, a value is only its dot
            return {
              value, symbolSize: named ? 9 : alone || rows.length <= 24 ? 6 : 0,
              label: { ...text, show: named, color: colour('ink'), fontWeight: 600, distance: 7, position: value === high ? ('top' as const) : ('bottom' as const), align: i === 0 ? ('left' as const) : i === rows.length - 1 ? ('right' as const) : ('center' as const), formatter: () => texts[i] },
            };
          }),
        }],
      };
    }

    // The name and the value stand above the bar, so a long name or a large number never squeezes the bars, on any screen.
    const shift = 10 + ((this.lines() - 1) * LINE) / 2;
    const above = { type: 'category' as const, data: names, inverse: true, axisTick: { show: false }, splitLine: { show: false } };
    const label = { ...text, inside: true, margin: 0, interval: 0, verticalAlign: 'bottom' as const, padding: [0, 0, 7, 0], color: colour('ink') };
    return {
      ...common,
      grid: { left: 0, right: 0, top: shift, bottom: -shift, outerBoundsMode: 'none' as const },
      xAxis: { type: 'value' as const, show: false, min: Math.min(0, low), max: Math.max(0, high) },
      yAxis: [
        { ...above, z: 3, axisLine: { show: low < 0, lineStyle: { color: colour('edge') } }, axisLabel: { ...label, align: 'left' as const, width: this.room(), overflow: 'break' as const, lineHeight: LINE, height: this.lines() * LINE, lineOverflow: 'truncate' as const } },
        { ...above, z: 3, axisLine: { show: false }, axisLabel: { ...label, align: 'right' as const, fontWeight: 600, formatter: (_: string, i: number) => texts[i] } },
      ],
      series: [{
        ...series, type: 'bar' as const, barWidth: 10,
        // The highest bar is the one most questions are about, so only it gets the full colour.
        data: drawn.map((value) => (value === high ? value : { value, itemStyle: { color: colour('teal-soft') } })),
      }],
    };
  }
}
