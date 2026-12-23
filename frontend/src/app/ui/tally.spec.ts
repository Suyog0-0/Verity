import { TestBed } from '@angular/core/testing';
import { rowsPerMark, Tally } from './tally';

describe('Tally', () => {
  it('uses a round number of rows per mark and stays under about 500 marks', () => {
    expect([0, 1, 500, 501, 17_640, 2_000_000].map((rows) => rowsPerMark(rows))).toEqual([1, 1, 1, 2, 40, 4000]);
    expect(rowsPerMark(7922, 200)).toBe(40); // one line on a laptop
  });

  it('draws the real proportions and never hides a small exception', async () => {
    TestBed.configureTestingModule({ imports: [Tally] });
    const f = TestBed.createComponent(Tally);
    const marks = async (clean: number, aside: number, copies: number, each: number) => {
      Object.entries({ clean, aside, copies, each }).forEach(([k, v]) => f.componentRef.setInput(k, v));
      await f.whenStable();
      return ['clean', 'aside', 'copy'].map((k) => f.nativeElement.querySelector(`path.${k}`).getAttribute('d').split('M').length - 1);
    };
    expect(await marks(17_089, 461, 90, 40)).toEqual([427, 12, 2]);
    expect(await marks(0, 0, 0, 1)).toEqual([0, 0, 0]);
    expect(await marks(17_600, 1, 0, 40)).toEqual([440, 1, 0]);
  });
});
