import { Rule } from './batch-api';
import { readAs, rewriting, shaped, whySame, written } from './rules';

describe('readAs', () => {
  it('says how a file was read, or that it could be read in several ways', () => {
    const some = { records: 1200, columns: 5 };
    expect(readAs({ formats: [{ kind: 'delimited', separator: '\t', ...some }] })).toBe('Text separated by tabs, 1,200 records');
    expect(readAs({ formats: [{ kind: 'json', records: 1, columns: 5 }] })).toBe('JSON, 1 record');
    expect(readAs({ formats: [{ kind: 'labels', starts: 'label', ...some }] })).toBe('Labels and values, where the first label starts a record, 1,200 records');
    expect(readAs({ formats: [{ kind: 'labels', starts: 'blank', ...some }, { kind: 'labels', starts: 'label', ...some }] })).toContain('can be read in 2 ways');
    expect(readAs({ formats: [{ kind: 'aligned', ...some, names: false, uneven: 3 }] })).toBe('Text lined up in columns, 1,200 records, without names for the columns. 3 records don’t fit the columns and will be looked at one by one');
  });
});

describe('what a step does', () => {
  it('shows the same day in every format the worker reads, and knows each again', () => {
    const days = { 'YYYY/MM/DD': '2020/04/03', 'DD Mon YYYY': '03 Apr 2020', 'Mon DD, YYYY': 'Apr 03, 2020', 'DD/MM/YYYY': '03/04/2020', 'M/D/YYYY': '4/3/2020', 'D.M.YYYY': '3.4.2020', YYYYMMDD: '20200403',
      'DD-Mon-YYYY': '03-Apr-2020', 'DD Month YYYY': '03 April 2020', 'Month DD, YYYY': 'April 03, 2020', 'YYYY-MM-DD hh:mm': '2020-04-03 14:30' };
    for (const [format, day] of Object.entries(days)) {
      expect(written(format)).toBe(day);
      expect(Object.keys(days).filter((f) => shaped(f).test(day) && shaped(format).test(day)), day).toContain(format);
    }
    expect(shaped('D.M.YYYY').test('3/4/2020')).toBe(false); // the point is a point
    expect(shaped('YYYY-MM-DD hh:mm').test('2020-04-03T14:30:00Z')).toBe(true);
  });

  it('gives an example for ids and whole numbers, and names what nobody can see', () => {
    const rule = (op: string, column: string) => rewriting({ op, column } as Rule);
    expect(rule('tidy_id', 'claim_id')).toMatchObject({ from: 'cl-000001', to: 'CL000001' });
    expect(rule('read_whole', 'age')).toMatchObject({ from: '45.0', to: '45' });
    expect([whySame(' West ', 'West'), whySame('We\u200bst', 'West'), whySame('North\u00a0East', 'North East'), whySame('W', 'West')]).toEqual(
      ['spaces around the value were removed', 'characters nobody can see were removed', 'characters nobody can see were removed', null]);
  });
});
