import { afterRenderEffect, Component, computed, DestroyRef, ElementRef, inject, input, viewChild } from '@angular/core';
import { BarChart, LineChart } from 'echarts/charts';
import { GridComponent, TooltipComponent } from 'echarts/components';
import { init, use } from 'echarts/core';
import { SVGRenderer } from 'echarts/renderers';
import { AskAnswer, columnName, shownNumber } from './ask-api';

use([BarChart, LineChart, GridComponent, TooltipComponent, SVGRenderer]);

/** One series in one colour. The table under it holds the same numbers, for anyone who can't use the picture. */
@Component({
  selector: 'app-answer-chart',
  template: `<div #box role="img" [attr.aria-label]="label()" [style.height.px]="height()"></div>`,
})
export class AnswerChart {
  readonly answer = input.required<AskAnswer>();
  private readonly box = viewChild.required<ElementRef<HTMLElement>>('box');
  private readonly number = computed(() => this.answer().columns.findIndex((c, i) => i > 0 && c.type === 'number'));
  protected readonly label = computed(() => `${this.answer().chart === 'line' ? 'Line' : 'Bar'} chart. ${this.answer().headline} The table below has every value.`);
  protected readonly height = computed(() => (this.answer().chart === 'line' ? 340 : this.answer().rows.length * 46 + 12));

  constructor() {
    let chart: ReturnType<typeof init> | undefined;
    const resize = new ResizeObserver(() => chart?.resize());
    inject(DestroyRef).onDestroy(() => {
      resize.disconnect();
      chart?.dispose();
    });
    afterRenderEffect(() => {
      const element = this.box().nativeElement;
      if (!chart) {
        chart = init(element, null, { renderer: 'svg' });
        resize.observe(element);
      }
      chart.setOption(this.options(), true);
      chart.resize(); // the height depends on the answer
    });
  }

  private options() {
    const { rows, columns, chart } = this.answer();
    const css = getComputedStyle(document.documentElement);
    const colour = (name: string) => css.getPropertyValue(`--color-${name}`).trim();
    const text = { color: colour('muted'), fontFamily: css.getPropertyValue('--font-sans'), fontSize: 13 };
    const line = chart === 'line';
    const drawn = rows.map((r) => r[this.number()]);
    const top = Math.max(...drawn.map((v) => (typeof v === 'number' ? v : -Infinity)));
    const labels = { type: 'category' as const, data: rows.map((r) => String(r[0] ?? '(none)')), axisTick: { show: false }, axisLine: { lineStyle: { color: colour('line') } }, axisLabel: text };
    const shown = (value: unknown) => (typeof value === 'number' ? shownNumber(value) : 'No value');
    const values = { type: 'value' as const, splitLine: { show: line, lineStyle: { color: colour('line') } }, axisLabel: { ...text, show: line, formatter: shown } };
    return {
      animation: false,
      grid: { left: 0, right: line ? 16 : 88, top: line ? 12 : 4, bottom: 4, outerBoundsMode: 'same' as const },
      tooltip: { trigger: 'axis' as const, axisPointer: { type: line ? ('line' as const) : ('shadow' as const) }, textStyle: { ...text, color: colour('ink') }, valueFormatter: shown, confine: true },
      xAxis: line ? { ...labels, boundaryGap: false } : values,
      yAxis: line ? values : { ...labels, inverse: true },
      series: [{
        name: columnName(columns[this.number()].name),
        // The highest bar is the one most questions are about, so only it gets the full colour.
        data: drawn.map((value) => (line || value === top ? value : { value, itemStyle: { color: colour('teal-soft') } })),
        color: colour('teal'),
        ...(line
          ? { type: 'line' as const, lineStyle: { width: 2 }, symbolSize: 8, showSymbol: rows.length <= 24 }
          : { type: 'bar' as const, barMaxWidth: 28, itemStyle: { borderRadius: [0, 2, 2, 0] }, label: { ...text, show: true, position: 'right' as const, color: colour('ink'), formatter: (p: { value: unknown }) => (p.value === null ? '' : shown(p.value)) } }),
      }],
    };
  }
}
