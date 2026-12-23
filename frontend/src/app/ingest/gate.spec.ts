import { TestBed } from '@angular/core/testing';
import { Gate, placeOf } from './gate';

describe('Gate', () => {
  it('draws one stroke per step: done, current and still to come', async () => {
    TestBed.configureTestingModule({ imports: [Gate] });
    const f = TestBed.createComponent(Gate);
    const strokes = async (status: string) => {
      f.componentRef.setInput('status', status);
      await f.whenStable();
      return [...f.nativeElement.querySelectorAll('path')].map((p) => p.getAttribute('class')).sort();
    };
    expect(await strokes('ready_for_review')).toEqual(['done', 'done', 'done', 'later', 'now you']);
    expect(await strokes('load_failed')).toEqual(['done', 'done', 'done', 'done', 'now stopped']);
    expect(await strokes('loaded')).toEqual(['done', 'done', 'done', 'done', 'last']);
    expect(await strokes('')).toEqual(Array(5).fill('later')); // nothing is known yet
  });

  it('says whose turn it is', () => {
    expect(['collecting', 'ready_for_processing', 'blocked', 'result_rejected', 'loaded'].map((s) => placeOf(s)[1])).toEqual(['you', 'verity', 'stopped', 'closed', 'done']);
  });
});
